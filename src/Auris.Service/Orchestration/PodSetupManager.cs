using Auris.Contracts.Firmware;
using Auris.Contracts.Pipe;
using Auris.Service.Commands;
using Auris.Service.Firmware;
using Auris.Service.Settings;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Orchestration;

/// <summary>
/// The Pod-setup session (docs/root/05-interoperability.md §5.8). Orchestrator-thread only. Two things live here, kept apart:
/// <list type="bullet">
/// <item>The <b>session</b> is a lock: one pipe connection at a time may set up a Pod. It is taken by
/// <c>start-pod-detection</c> and held through timeouts and a running setup, until its owner sends
/// <c>stop-pod-detection</c>, disconnects, or a setup ends — after which Nexus shows the result and returns to its page,
/// so nothing is left to protect.</item>
/// <item><b>Detection</b> is only the window inside it in which arriving loaders become candidates. Its timeout, or a
/// setup starting, closes it; departures still remove candidates; <c>start-pod-detection</c> from the owner reopens it.</item>
/// </list>
/// Outside a session every loader that is not a known Pod's is left alone (docs/service/23-pod-firmware-update.md §23.4).
/// Inside one a candidate is only read; it is written only by <c>setup-pod</c>, through a <see cref="FirmwareUpdateRun"/>
/// in setup mode.
/// </summary>
public sealed class PodSetupManager(
    IOrchestratorInbox inbox,
    FirmwareUpdateManager firmware,
    DeviceRegistry registry,
    EventPublisher publisher,
    ISettingsManager settings,
    ILoaderOpener opener,
    TimeProvider time,
    ILogger<PodSetupManager> logger)
{
    /// <summary>The flash a Pod needs (docs/pod/10-firmware-update.md §10.4: two slots, settings and blob regions).</summary>
    public const long RequiredFlashBytes = 16L * 1024 * 1024;

    private readonly Dictionary<string, PodCandidate> _candidates = new(StringComparer.OrdinalIgnoreCase);
    private Guid? _owner;
    private PodDetectionState _state = PodDetectionState.Ended;
    private string? _settingUp;
    private ITimer? _timer;

    /// <summary>Bumped whenever detection (re)opens, so a timeout or a read from an earlier window is recognised as stale.</summary>
    private int _window;

    public CommandResult Start(Guid caller)
    {
        if (_owner is { } owner && owner != caller)
        {
            return CommandResult.Error(CommandStatus.Conflict, "A Pod setup is already in progress in another Auris Nexus window.");
        }

        if (_state == PodDetectionState.SettingUp)
        {
            return CommandResult.Error(CommandStatus.Conflict, "A Pod setup is running; detection can start again once it ends.");
        }

        var restart = _owner is not null;
        _owner = caller;
        _window++;
        _state = PodDetectionState.Detecting;
        _candidates.Clear();

        _timer?.Dispose();
        var window = _window;
        _timer = time.CreateTimer(_ => inbox.Post(new PodDetectionTimedOut(window)), null,
            TimeSpan.FromSeconds(settings.Current.PodDetectionTimeoutS), Timeout.InfiniteTimeSpan);

        // docs/root/05-interoperability.md §5.8's one enumeration pass: the loader watcher already reports every loader present, so the
        // ones it has seen are this window's starting candidates; arrivals add to them from here.
        foreach (var (serial, path) in firmware.PresentLoaders())
        {
            if (!firmware.IsRunning(serial)) // a known Pod mid-update holds its loader
            {
                Read(serial, path);
            }
        }

        logger.LogInformation("Pod detection {How} for pipe client {Caller}", restart ? "restarted" : "started", caller);
        var info = Snapshot();
        Announce();
        return CommandResult.Ok(info, "Detecting boards in their USB loader.");
    }

    public CommandResult Stop(Guid caller)
    {
        if (_owner != caller)
        {
            return CommandResult.Ok(message: "No Pod setup session is held by this connection.");
        }

        Release(caller);
        return CommandResult.Ok(message: _owner is null ? "Pod setup session ended." : "The Pod setup session ends when the running setup finishes.");
    }

    /// <summary>The owning connection went away — closed or killed. Same as its stop.</summary>
    public void OnClientDisconnected(Guid client)
    {
        if (_owner == client)
        {
            Release(client);
        }
    }

    public CommandResult Setup(Guid caller, string serial, FirmwareImage image)
    {
        if (_owner != caller)
        {
            return CommandResult.Error(CommandStatus.Conflict, "Start Pod detection first: a board can be set up only from the session that found it.");
        }

        if (_state == PodDetectionState.SettingUp)
        {
            return CommandResult.Error(CommandStatus.Conflict, $"Board {_settingUp} is already being set up.");
        }

        // docs/root/05-interoperability.md §5.8: the choice may come after the window closed, so presence is checked now, not trusted from the list.
        if (!_candidates.TryGetValue(serial, out var candidate) || firmware.LoaderOf(serial) is not { } loader)
        {
            return CommandResult.Error(CommandStatus.NotFound, $"Board {serial} is not a detected board in its USB loader any more.");
        }

        if (candidate.InUse || candidate.FlashSizeBytes is not { } flash)
        {
            return CommandResult.Error(CommandStatus.Conflict, $"Board {serial} could not be read: another program may be using it.");
        }

        if (flash < RequiredFlashBytes)
        {
            return CommandResult.Error(CommandStatus.Conflict, $"Board {serial} has {flash / (1024 * 1024)} MB of flash; an Auris Pod needs 16 MB.");
        }

        var blockBytes = (uint)(settings.Current.PodSetupEraseBlockKb * 1024) / PodFlashLayout.SectorSize * PodFlashLayout.SectorSize;
        var result = firmware.StartSetup(serial, loader, image, new FactorySetup(flash, blockBytes));
        if (result.Status != CommandStatus.Ok)
        {
            return result;
        }

        _timer?.Dispose();
        _timer = null;
        _state = PodDetectionState.SettingUp;
        _settingUp = serial;
        logger.LogInformation("Board {Serial}: Pod setup with firmware {Version} started ({Kind})",
            serial, image.Version, candidate.IsKnownPod ? "reinstalling a known Pod" : "new board");
        Announce();
        return result;
    }

    public void OnTimedOut(int window)
    {
        if (window != _window || _state != PodDetectionState.Detecting)
        {
            return; // a window that has since been reopened, or closed by a setup
        }

        _timer?.Dispose();
        _timer = null;
        _state = PodDetectionState.TimedOut;
        logger.LogInformation("Pod detection window closed after {Seconds} s; {Count} candidate(s) listed", settings.Current.PodDetectionTimeoutS, _candidates.Count);
        Announce();
    }

    public void OnLoaderArrived(string serial, string path)
    {
        if (_state == PodDetectionState.Detecting)
        {
            Read(serial, path);
        }
    }

    /// <summary>A loader left: its candidate goes, whether or not detection is still open.</summary>
    public void OnLoaderDeparted(string serial)
    {
        if (_owner is not null && _settingUp != serial && _candidates.Remove(serial))
        {
            Announce();
        }
    }

    public void OnCandidateRead(PodCandidateRead read)
    {
        if (read.Window != _window || _state != PodDetectionState.Detecting || firmware.LoaderOf(read.Candidate.Serial) is null)
        {
            return; // read in an earlier window, after the window closed, or the board left meanwhile
        }

        if (read.Candidate.FlashSizeBytes is { } flash && flash < RequiredFlashBytes)
        {
            // docs/root/05-interoperability.md §5.8: a board that cannot hold a Pod is not offered at all; the log says why it never showed up.
            logger.LogInformation("Board {Serial} has {Bytes} bytes of flash, less than an Auris Pod needs; not listed", read.Candidate.Serial, flash);
            return;
        }

        _candidates[read.Candidate.Serial] = read.Candidate;
        Announce();
    }

    /// <summary>A firmware run reported; a final report of this session's setup ends the setup and the session with it.</summary>
    public void OnFirmwareUpdateReported(FirmwareUpdateInfo info)
    {
        if (_settingUp is null || !string.Equals(info.Serial, _settingUp, StringComparison.OrdinalIgnoreCase)
            || info.Phase is not (FirmwareUpdatePhase.Done or FirmwareUpdatePhase.Failed or FirmwareUpdatePhase.Cancelled))
        {
            return;
        }

        _settingUp = null;
        if (_owner is { } owner)
        {
            End(owner);
        }
    }

    private void Release(Guid caller)
    {
        if (_state == PodDetectionState.SettingUp)
        {
            // A half-done erase is never abandoned: the lock goes when the setup ends, as it always does.
            logger.LogInformation("Pod setup session of pipe client {Caller} ends when the running setup finishes", caller);
            return;
        }

        End(caller);
    }

    private void End(Guid owner)
    {
        _timer?.Dispose();
        _timer = null;
        _window++;
        _candidates.Clear();
        _state = PodDetectionState.Ended;
        logger.LogInformation("Pod setup session of pipe client {Caller} ended", owner);
        Announce();
        _owner = null;
    }

    /// <summary>
    /// Opens the loader off the Orchestrator's thread (docs/service/04-concurrency.md §4: never block on I/O in a mailbox) and posts what
    /// it read. A board another program holds cannot be opened, and is listed as in use.
    /// </summary>
    private void Read(string serial, string path)
    {
        var window = _window;
        var known = registry.TryGetPod(serial, out var pod) && pod.IsPersisted;
        _ = Task.Run(async () =>
        {
            PodCandidate candidate;
            try
            {
                await using var loader = await opener.OpenAsync(path, CancellationToken.None);
                var info = await loader.GetChipInfoAsync(CancellationToken.None);
                candidate = new PodCandidate(serial, info.FlashSizeBytes, known, InUse: false);
            }
            catch (IOException ex)
            {
                logger.LogInformation("Board {Serial} in its loader could not be read, listed as in use: {Error}", serial, ex.Message);
                candidate = new PodCandidate(serial, null, known, InUse: true);
            }

            inbox.Post(new PodCandidateRead(window, candidate));
        });
    }

    private PodDetectionInfo Snapshot() =>
        new(_state, [.. _candidates.Values.OrderBy(c => c.Serial, StringComparer.OrdinalIgnoreCase)]);

    private void Announce()
    {
        if (_owner is { } owner)
        {
            publisher.PodDetectionChanged(owner, Snapshot());
        }
    }
}
