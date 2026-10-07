using System.Threading.Channels;
using Auris.Contracts.Firmware;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Firmware;

/// <summary>Opens a boot ROM loader by its device interface path — the native half, kept out of the update's logic.</summary>
public interface ILoaderOpener
{
    Task<IPicoboot> OpenAsync(string devicePath, CancellationToken cancellationToken);
}

/// <summary>The waits of one update, read when it starts (docs/service/03-macro-architecture.md §3.8.1: developer tunables).</summary>
public readonly record struct FirmwareUpdateTimeouts(TimeSpan LoaderAck, TimeSpan LoaderWait, TimeSpan Restart);

/// <summary>
/// A Pod setup instead of an update (docs/root/05-interoperability.md §5.8): the whole flash is erased to factory, then the image is
/// installed into slot A with the partition table — whatever the board held before.
/// </summary>
public readonly record struct FactorySetup(long FlashBytes, uint EraseBlockBytes);

/// <summary>
/// One Pod's firmware update, start to finish (docs/service/23-pod-firmware-update.md §23.1): into the loader — by command or by
/// the user's hands (docs/service/23-pod-firmware-update.md §23.4) — then the slot write (docs/service/23-pod-firmware-update.md §23.3) and the trial boot, until the new firmware answers. Runs on
/// its own task; everything it learns from outside (the Pod's ack, a loader appearing, the Pod coming back) arrives as a
/// signal from the Orchestrator, and every phase it enters is reported back through <c>report</c>, which posts to the
/// Orchestrator's mailbox — nothing here touches the registry.
/// </summary>
public sealed class FirmwareUpdateRun
{
    private readonly Channel<Signal> _signals = Channel.CreateUnbounded<Signal>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly string _serial;
    private readonly FirmwareImage _image;
    private readonly Func<bool> _sendEnterLoader;
    private readonly ILoaderOpener _opener;
    private readonly ReadOnlyMemory<byte> _partitionTable;
    private readonly FirmwareUpdateTimeouts _timeouts;
    private readonly FactorySetup? _setup;
    private readonly TimeProvider _time;
    private readonly Action<FirmwareUpdateInfo> _report;
    private readonly ILogger _logger;
    private string? _loaderPath;
    private bool _loaderComposite;
    private volatile FirmwareUpdatePhase _phase = FirmwareUpdatePhase.WaitingForLoader;

    /// <param name="sendEnterLoader">
    /// Asks the Pod to enter its loader; null when it cannot be asked — legacy firmware, or not connected — and the user
    /// has to do it (docs/service/23-pod-firmware-update.md §23.4).
    /// </param>
    /// <param name="loaderPresent">The Pod's loader, when it is already there: a failed update, or the button pressed.</param>
    /// <param name="setup">Set for a Pod setup, whose board is always already in its loader.</param>
    public FirmwareUpdateRun(
        string serial,
        FirmwareImage image,
        Func<bool>? sendEnterLoader,
        (string Path, bool Composite)? loaderPresent,
        ILoaderOpener opener,
        ReadOnlyMemory<byte> partitionTable,
        FirmwareUpdateTimeouts timeouts,
        TimeProvider time,
        Action<FirmwareUpdateInfo> report,
        ILogger logger,
        FactorySetup? setup = null)
    {
        _serial = serial;
        _image = image;
        _sendEnterLoader = sendEnterLoader ?? (() => false);
        Automatic = sendEnterLoader is not null;
        _opener = opener;
        _partitionTable = partitionTable;
        _timeouts = timeouts;
        _time = time;
        _report = report;
        _logger = logger;
        _setup = setup;
        (_loaderPath, _loaderComposite) = loaderPresent is { } loader ? (loader.Path, loader.Composite) : (null, false);
    }

    public string Serial => _serial;

    public string Version => _image.Version;

    public bool Automatic { get; }

    public bool IsSetup => _setup is not null;

    public FirmwareUpdatePhase Phase => _phase;

    public Task Completion { get; private set; } = Task.CompletedTask;

    public void Start() => Completion = Task.Run(RunAsync);

    /// <summary>The Pod answered EnterLoader.</summary>
    public void OnAcknowledged() => _signals.Writer.TryWrite(new Signal(SignalKind.Acknowledged));

    /// <summary>This Pod's loader appeared.</summary>
    public void OnLoaderArrived(string path, bool composite) =>
        _signals.Writer.TryWrite(new Signal(SignalKind.LoaderArrived, Path: path, Composite: composite));

    /// <summary>The Pod is back as an Auris device and has handshaken, reporting this firmware.</summary>
    public void OnPodHandshake(FirmwareVersion? firmware) =>
        _signals.Writer.TryWrite(new Signal(SignalKind.PodBack, Firmware: firmware));

    /// <summary>Only while waiting for the user: once the loader is in use, an update is not abandoned half way.</summary>
    public bool TryCancel()
    {
        if (_phase != FirmwareUpdatePhase.WaitingForLoader)
        {
            return false;
        }

        return _signals.Writer.TryWrite(new Signal(SignalKind.Cancel));
    }

    /// <summary>Service is stopping: whatever is running stops, and the Pod is left where it is — in the loader, retryable.</summary>
    public async Task StopAsync()
    {
        await _stop.CancelAsync();
        await Completion.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        try
        {
            await IntoLoaderAsync(ct);
            if (_phase == FirmwareUpdatePhase.Cancelled)
            {
                return;
            }

            await WriteAsync(ct);

            Enter(FirmwareUpdatePhase.Restarting);
            var back = await WaitForAsync(SignalKind.PodBack, _timeouts.Restart, ct);
            if (back is null)
            {
                Fail($"The Pod did not come back within {_timeouts.Restart.TotalSeconds:0} s of restarting. It will return to its previous firmware at its next restart.");
                return;
            }

            if (back.Value.Firmware?.ToString() != _image.Version)
            {
                Fail($"The Pod came back with firmware {back.Value.Firmware?.ToString() ?? "unknown"}, not {_image.Version}: the new firmware did not start properly and the Pod returned to the previous one.");
                return;
            }

            Enter(FirmwareUpdatePhase.Done);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Fail("Auris Service stopped during the update.");
        }
        catch (Exception ex) when (ex is FirmwareImageException or IOException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Firmware update of Pod {Serial} failed", _serial);
            Fail(ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Firmware update of Pod {Serial} failed unexpectedly", _serial);
            Fail(ex.Message);
        }
    }

    /// <summary>docs/service/23-pod-firmware-update.md §23.4: by command when the firmware has it, otherwise — or when the Pod does not answer — through the user.</summary>
    private async Task IntoLoaderAsync(CancellationToken ct)
    {
        if (_loaderPath is not null)
        {
            return; // already there
        }

        if (Automatic)
        {
            Enter(FirmwareUpdatePhase.EnteringLoader);
            if (_sendEnterLoader())
            {
                // The ack, or the loader itself if the ack was lost on the way.
                var answer = await WaitForAnyAsync([SignalKind.Acknowledged, SignalKind.LoaderArrived], _timeouts.LoaderAck, ct);
                if (answer is { Kind: SignalKind.Acknowledged } && _loaderPath is null)
                {
                    // It acked and is rebooting: its loader is due within a second or so.
                    await WaitForAsync(SignalKind.LoaderArrived, _timeouts.Restart, ct);
                }

                if (_loaderPath is not null)
                {
                    return;
                }

                _logger.LogWarning("Pod {Serial} did not reach its loader by command; asking the user", _serial);
            }
        }

        Enter(FirmwareUpdatePhase.WaitingForLoader);
        var arrived = await WaitForAnyAsync([SignalKind.LoaderArrived, SignalKind.Cancel], _timeouts.LoaderWait, ct);
        if (arrived is { Kind: SignalKind.Cancel })
        {
            Enter(FirmwareUpdatePhase.Cancelled);
            return;
        }

        if (_loaderPath is null)
        {
            throw new IOException($"The Pod was not put into its loader within {_timeouts.LoaderWait.TotalMinutes:0} minutes.");
        }
    }

    private async Task WriteAsync(CancellationToken ct)
    {
        Enter(_setup is null ? FirmwareUpdatePhase.Writing : FirmwareUpdatePhase.Erasing, percent: 0);

        if (_loaderComposite)
        {
            // docs/service/23-pod-firmware-update.md §23.2: entered by the button, the loader has its drive on. Hide it first, so the user has nothing to copy
            // files onto during the update; the loader comes back in about a second as a single-interface device.
            var drivePath = _loaderPath!;
            _loaderPath = null;
            await using (var withDrive = await _opener.OpenAsync(drivePath, ct))
            {
                await withDrive.RebootAsync(PicobootReboot.TypeBootsel, 10, PicobootReboot.BootselDisableMassStorage, 0, ct);
            }

            await WaitForAsync(SignalKind.LoaderArrived, _timeouts.Restart, ct, requireSingleInterface: true);
            if (_loaderPath is null)
            {
                throw new IOException("The Pod's loader did not come back after hiding its drive.");
            }
        }

        await using var loader = await _opener.OpenAsync(_loaderPath!, ct);
        var writer = new SlotWriter(loader, _partitionTable);
        SlotPlan plan;
        if (_setup is { } setup)
        {
            _logger.LogInformation("Board {Serial}: erasing {Bytes} bytes of flash to factory for a Pod setup", _serial, setup.FlashBytes);
            var lastErase = -1;
            await new FactoryEraser(loader, setup.FlashBytes, setup.EraseBlockBytes).EraseAsync(
                new InlineProgress<int>(percent =>
                {
                    if (percent != lastErase)
                    {
                        lastErase = percent;
                        Enter(FirmwareUpdatePhase.Erasing, percent);
                    }
                }),
                ct);

            // Erased flash: the table goes in first, then slot A — the migration's order (docs/pod/10-firmware-update.md §10.4).
            plan = new SlotPlan(0, WritePartitionTable: true, "Pod setup onto erased flash");
            Enter(FirmwareUpdatePhase.Writing, percent: 0);
        }
        else
        {
            plan = await writer.PlanAsync(ct);
        }

        _logger.LogInformation("Pod {Serial}: writing firmware {Version} into slot {Slot} ({Reason})",
            _serial, _image.Version, PodFlashLayout.SlotName(plan.Slot), plan.Reason);

        var last = -1;
        var progress = new InlineProgress<WriteProgress>(p =>
        {
            // One report per percent at most: a full image is ~190 steps, each worth an event to nobody.
            if (p.Percent != last)
            {
                last = p.Percent;
                Enter(p.Verifying ? FirmwareUpdatePhase.Verifying : FirmwareUpdatePhase.Writing, p.Percent);
            }
        });
        await writer.WriteAsync(plan, _image, progress, ct);
        _loaderPath = null; // it rebooted
    }

    private async Task<Signal?> WaitForAsync(SignalKind kind, TimeSpan timeout, CancellationToken ct, bool requireSingleInterface = false) =>
        await WaitForAnyAsync([kind], timeout, ct, requireSingleInterface);

    /// <summary>
    /// The next signal of one of <paramref name="kinds"/>, or null on timeout. A loader arrival is remembered whenever it
    /// comes, so one that lands while something else is awaited is never lost.
    /// </summary>
    private async Task<Signal?> WaitForAnyAsync(SignalKind[] kinds, TimeSpan timeout, CancellationToken ct, bool requireSingleInterface = false)
    {
        using var timer = new CancellationTokenSource(timeout, _time);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
        try
        {
            while (true)
            {
                var signal = await _signals.Reader.ReadAsync(deadline.Token);
                if (signal.Kind == SignalKind.LoaderArrived)
                {
                    if (requireSingleInterface && signal.Composite)
                    {
                        continue;
                    }

                    (_loaderPath, _loaderComposite) = (signal.Path, signal.Composite);
                }

                if (kinds.Contains(signal.Kind))
                {
                    return signal;
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // the deadline, not a stop
        }
    }

    private void Enter(FirmwareUpdatePhase phase, int? percent = null)
    {
        _phase = phase;
        _report(new FirmwareUpdateInfo(_serial, phase, _image.Version, percent, null));
    }

    private void Fail(string error)
    {
        _phase = FirmwareUpdatePhase.Failed;
        _report(new FirmwareUpdateInfo(_serial, FirmwareUpdatePhase.Failed, _image.Version, null, error));
    }

    private enum SignalKind
    {
        Acknowledged,
        LoaderArrived,
        PodBack,
        Cancel,
    }

    private readonly record struct Signal(SignalKind Kind, string? Path = null, bool Composite = false, FirmwareVersion? Firmware = null);

    private sealed class InlineProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
