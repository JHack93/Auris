using Auris.Contracts.Firmware;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Commands;
using Auris.Service.Firmware;
using Auris.Service.Settings;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Orchestration;

/// <summary>
/// Starts and tracks Pod firmware updates (docs/service/23-pod-firmware-update.md §23) and knows which Pods' boot ROM loaders are
/// present. Orchestrator-thread only, like Pairing Manager: it owns no device state of its own — a run reports through
/// the mailbox, and the Orchestrator applies each report to the Pod's entry — and it hands each run what the
/// Orchestrator hears (the Pod's ack, a loader arriving, the Pod coming back).
/// </summary>
public sealed class FirmwareUpdateManager(
    IOrchestratorInbox inbox,
    ISettingsManager settings,
    ILoaderOpener opener,
    TimeProvider time,
    ILoggerFactory loggers)
{
    /// <summary>The first firmware that understands <c>EnterLoader</c> (docs/service/23-pod-firmware-update.md §23.4); anything older needs the user's hands.</summary>
    public static readonly FirmwareVersion FirstWithEnterLoader = new(0, 6, 0);

    private readonly ILogger _logger = loggers.CreateLogger<FirmwareUpdateManager>();
    private readonly Dictionary<string, FirmwareUpdateRun> _runs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Serial, bool Composite)> _loaders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each running update's last report, for a client that missed the pushes (docs/service/23-pod-firmware-update.md §23.1).</summary>
    private readonly Dictionary<string, FirmwareUpdateInfo> _latest = new(StringComparer.OrdinalIgnoreCase);

    public string? LoaderPathOf(string serial) => LoaderOf(serial)?.Path;

    /// <summary>Every loader present, one per serial — Pod setup's starting candidates (docs/root/05-interoperability.md §5.8).</summary>
    public IEnumerable<(string Serial, string Path)> PresentLoaders() =>
        _loaders.GroupBy(l => l.Value.Serial, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.First().Key));

    public bool IsRunning(string serial) => _runs.ContainsKey(serial);

    /// <summary>Where every running update is now, as last reported; a finished one is not listed.</summary>
    public IReadOnlyList<FirmwareUpdateInfo> Running() => [.. _latest.Values.OrderBy(u => u.Serial, StringComparer.Ordinal)];

    public bool IsLoaderPresent(string serial) => _loaders.Values.Any(l => string.Equals(l.Serial, serial, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// docs/service/23-pod-firmware-update.md §23.1 step 1: the image was already checked (<see cref="FirmwareImage"/>), so the Pod may now be touched. A Pod
    /// whose firmware understands EnterLoader and is connected is put into its loader by command; any other — legacy,
    /// silent, not connected — waits for the user.
    /// </summary>
    public CommandResult Start(PodEntry pod, FirmwareImage image)
    {
        if (_runs.ContainsKey(pod.Serial))
        {
            return CommandResult.Error(CommandStatus.Conflict, $"Pod {pod.Serial} is already being updated.");
        }

        var automatic = pod.IsPresent && pod.FirmwareVersion is { } firmware && AtLeast(firmware, FirstWithEnterLoader);
        var current = settings.Current;
        var run = new FirmwareUpdateRun(
            pod.Serial,
            image,
            automatic ? pod.Link.TrySendEnterLoader : null,
            LoaderOf(pod.Serial),
            opener,
            PodPartitionTable.Bytes,
            new FirmwareUpdateTimeouts(
                TimeSpan.FromMilliseconds(current.FirmwareLoaderAckTimeoutMs),
                TimeSpan.FromSeconds(current.FirmwareLoaderWaitTimeoutS),
                TimeSpan.FromSeconds(current.FirmwareRestartTimeoutS)),
            time,
            info => inbox.Post(new FirmwareUpdateReported(info)),
            loggers.CreateLogger<FirmwareUpdateRun>());

        return Begin(run, pod.Serial, image, automatic);
    }

    /// <summary>
    /// A Pod setup (docs/root/05-interoperability.md §5.8): the board is already in its loader, picked by the user from the detection
    /// session, which has checked it. Same run as an update, in setup mode: erase to factory, then install into slot A.
    /// </summary>
    public CommandResult StartSetup(string serial, (string Path, bool Composite) loader, FirmwareImage image, FactorySetup setup)
    {
        if (_runs.ContainsKey(serial))
        {
            return CommandResult.Error(CommandStatus.Conflict, $"Board {serial} is already being written.");
        }

        var current = settings.Current;
        var run = new FirmwareUpdateRun(
            serial,
            image,
            sendEnterLoader: null,
            loader,
            opener,
            PodPartitionTable.Bytes,
            new FirmwareUpdateTimeouts(
                TimeSpan.FromMilliseconds(current.FirmwareLoaderAckTimeoutMs),
                TimeSpan.FromSeconds(current.FirmwareLoaderWaitTimeoutS),
                TimeSpan.FromSeconds(current.FirmwareRestartTimeoutS)),
            time,
            info => inbox.Post(new FirmwareUpdateReported(info)),
            loggers.CreateLogger<FirmwareUpdateRun>(),
            setup);
        return Begin(run, serial, image, automatic: false);
    }

    private CommandResult Begin(FirmwareUpdateRun run, string serial, FirmwareImage image, bool automatic)
    {
        var inLoader = LoaderOf(serial) is not null;
        var firstPhase = run.IsSetup ? FirmwareUpdatePhase.Erasing
            : inLoader ? FirmwareUpdatePhase.Writing
            : automatic ? FirmwareUpdatePhase.EnteringLoader
            : FirmwareUpdatePhase.WaitingForLoader;

        var first = new FirmwareUpdateInfo(serial, firstPhase, image.Version, firstPhase is FirmwareUpdatePhase.Writing or FirmwareUpdatePhase.Erasing ? 0 : null, null);
        _runs.Add(serial, run);
        _latest[serial] = first;
        _logger.LogInformation("Pod {Serial}: firmware {Kind} to {Version} started ({How})",
            serial, run.IsSetup ? "setup" : "update", image.Version, inLoader ? "already in its loader" : automatic ? "by command" : "through the user");
        run.Start();
        return CommandResult.Ok(
            first,
            run.IsSetup ? $"Setting up board {serial} with firmware {image.Version}." : $"Updating Pod {serial} to firmware {image.Version}.");
    }

    public CommandResult Cancel(string serial)
    {
        if (!_runs.TryGetValue(serial, out var run))
        {
            return CommandResult.Error(CommandStatus.Conflict, $"No firmware update is running on Pod {serial}.");
        }

        return run.TryCancel()
            ? CommandResult.Ok(message: $"Cancelling the firmware update of Pod {serial}.")
            : CommandResult.Error(CommandStatus.Conflict, $"The firmware update of Pod {serial} is already writing and can no longer be cancelled.");
    }

    /// <summary>A run's own report. A final one ends the run; the Orchestrator applies the phase to the Pod either way.</summary>
    public void OnReported(FirmwareUpdateInfo info)
    {
        if (info.Phase is FirmwareUpdatePhase.Done or FirmwareUpdatePhase.Failed or FirmwareUpdatePhase.Cancelled)
        {
            _latest.Remove(info.Serial);
            if (_runs.Remove(info.Serial))
            {
                var level = info.Phase == FirmwareUpdatePhase.Failed ? LogLevel.Warning : LogLevel.Information;
                _logger.Log(level, "Pod {Serial}: firmware update to {Version} {Outcome}{Detail}",
                    info.Serial, info.Version, info.Phase.ToString().ToLowerInvariant(), info.Error is null ? "" : $": {info.Error}");
            }
        }
        else if (_runs.ContainsKey(info.Serial))
        {
            _latest[info.Serial] = info;
        }
    }

    public void OnAcknowledged(string serial)
    {
        if (_runs.TryGetValue(serial, out var run))
        {
            run.OnAcknowledged();
        }
    }

    /// <summary>Returns the serial the loader belongs to.</summary>
    public string OnLoaderArrived(LoaderArrived message)
    {
        _loaders[message.Path] = (message.Serial, message.Composite);
        if (_runs.TryGetValue(message.Serial, out var run))
        {
            run.OnLoaderArrived(message.Path, message.Composite);
        }

        return message.Serial;
    }

    /// <summary>Returns the serial the departed loader belonged to, if it was known.</summary>
    public string? OnLoaderDeparted(string path) => _loaders.Remove(path, out var loader) ? loader.Serial : null;

    /// <summary>The Pod handshook again; a run waiting for it to come back after the restart learns its firmware.</summary>
    public void OnPodSession(PodEntry pod)
    {
        if (_runs.TryGetValue(pod.Serial, out var run) && run.Phase == FirmwareUpdatePhase.Restarting
            && pod.SessionState is Pods.PodSessionState.Compatible or Pods.PodSessionState.Incompatible)
        {
            run.OnPodHandshake(pod.FirmwareVersion);
        }
    }

    /// <summary>Service is stopping: every run stops where it is, which leaves a Pod in its loader, retryable (docs/service/23-pod-firmware-update.md §23.1).</summary>
    public Task StopAllAsync() => Task.WhenAll(_runs.Values.Select(run => run.StopAsync()));

    public (string Path, bool Composite)? LoaderOf(string serial)
    {
        foreach (var (path, loader) in _loaders)
        {
            if (string.Equals(loader.Serial, serial, StringComparison.OrdinalIgnoreCase))
            {
                return (path, loader.Composite);
            }
        }

        return null;
    }

    private static bool AtLeast(FirmwareVersion version, FirmwareVersion minimum) =>
        (version.Major, version.Minor, version.Patch).CompareTo((minimum.Major, minimum.Minor, minimum.Patch)) >= 0;
}
