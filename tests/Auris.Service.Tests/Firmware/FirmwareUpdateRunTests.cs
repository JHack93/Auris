using System.Threading.Channels;
using Auris.Contracts.Firmware;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Firmware;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Auris.Service.Tests.Firmware;

/// <summary>docs/service/23-pod-firmware-update.md §23.1/§23.4 — one update, from asking for the loader to the Pod coming back.</summary>
public class FirmwareUpdateRunTests
{
    private const string Serial = "716F4DA814D79F65";
    private static readonly FirmwareUpdateTimeouts Timeouts = new(TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(30));

    private readonly FakeTimeProvider _time = new();
    private readonly Channel<FirmwareUpdateInfo> _reports = Channel.CreateUnbounded<FirmwareUpdateInfo>();
    private readonly FakeLoaders _loaders = new();

    private FirmwareUpdateRun Run(Func<bool>? sendEnterLoader, (string, bool)? loaderPresent = null, FactorySetup? setup = null)
    {
        var image = FirmwareImage.Parse(TestImages.Uf2(TestImages.Image(sectors: 3)), "0.6.0");
        var run = new FirmwareUpdateRun(Serial, image, sendEnterLoader, loaderPresent, _loaders, PodPartitionTable.Bytes, Timeouts,
            _time, info => _reports.Writer.TryWrite(info), NullLogger.Instance, setup);
        run.Start();
        return run;
    }

    /// <summary>The next phase reported, skipping progress within the same phase.</summary>
    private async Task<FirmwareUpdateInfo> NextPhaseAsync(FirmwareUpdatePhase? current = null)
    {
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var info = await _reports.Reader.ReadAsync(guard.Token);
            if (info.Phase != current)
            {
                return info;
            }
        }
    }

    /// <summary>Reads reports until <paramref name="phase"/>; progress and the phases on the way are skipped.</summary>
    private async Task<FirmwareUpdateInfo> UntilAsync(FirmwareUpdatePhase phase)
    {
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var info = await _reports.Reader.ReadAsync(guard.Token);
            if (info.Phase == phase || info.Phase == FirmwareUpdatePhase.Failed)
            {
                return info;
            }
        }
    }

    /// <summary>
    /// The next phase after <paramref name="current"/>, advancing the fake clock by <paramref name="span"/> each round
    /// until one arrives. A phase is reported before the run arms the deadline that follows it, so a single advance
    /// right after the report could land before the timer exists.
    /// </summary>
    private async Task<FirmwareUpdateInfo> AfterElapsingAsync(TimeSpan span, FirmwareUpdatePhase current)
    {
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            _time.Advance(span);
            using var round = CancellationTokenSource.CreateLinkedTokenSource(guard.Token);
            round.CancelAfter(TimeSpan.FromMilliseconds(50));
            try
            {
                while (true)
                {
                    var info = await _reports.Reader.ReadAsync(round.Token);
                    if (info.Phase != current)
                    {
                        return info;
                    }
                }
            }
            catch (OperationCanceledException) when (!guard.IsCancellationRequested)
            {
            }
        }
    }

    [Fact]
    public async Task ByCommand_TheAckThenTheLoader_ThenWritingRestartingAndDone()
    {
        var asked = 0;
        var run = Run(() => { asked++; return true; });

        Assert.Equal(FirmwareUpdatePhase.EnteringLoader, (await NextPhaseAsync()).Phase);
        await WaitUntilAsync(() => Volatile.Read(ref asked) == 1); // reported first, then sent

        run.OnAcknowledged();
        run.OnLoaderArrived("loader", composite: false);
        Assert.Equal(FirmwareUpdatePhase.Restarting, (await UntilAsync(FirmwareUpdatePhase.Restarting)).Phase);
        Assert.NotNull(_loaders.Pod("loader").Rebooted);

        run.OnPodHandshake(new FirmwareVersion(0, 6, 0));
        Assert.Equal(FirmwareUpdatePhase.Done, (await NextPhaseAsync(FirmwareUpdatePhase.Restarting)).Phase);
    }

    [Fact]
    public async Task ByCommand_NoAck_FallsBackToTheUser()
    {
        var run = Run(() => true);
        Assert.Equal(FirmwareUpdatePhase.EnteringLoader, (await NextPhaseAsync()).Phase);

        Assert.Equal(FirmwareUpdatePhase.WaitingForLoader, (await AfterElapsingAsync(Timeouts.LoaderAck, FirmwareUpdatePhase.EnteringLoader)).Phase);
        run.OnLoaderArrived("loader", composite: false);
        Assert.Equal(FirmwareUpdatePhase.Restarting, (await UntilAsync(FirmwareUpdatePhase.Restarting)).Phase);
    }

    [Fact]
    public async Task ByCommand_ThatCannotBeSent_GoesStraightToTheUser()
    {
        Run(() => false); // the session is gone

        Assert.Equal(FirmwareUpdatePhase.EnteringLoader, (await NextPhaseAsync()).Phase);
        Assert.Equal(FirmwareUpdatePhase.WaitingForLoader, (await NextPhaseAsync(FirmwareUpdatePhase.EnteringLoader)).Phase);
    }

    [Fact]
    public async Task ThroughTheUser_CanBeCancelled_AndTheFlashIsNeverTouched()
    {
        var run = Run(sendEnterLoader: null); // legacy firmware

        Assert.Equal(FirmwareUpdatePhase.WaitingForLoader, (await NextPhaseAsync()).Phase);
        Assert.True(run.TryCancel());

        Assert.Equal(FirmwareUpdatePhase.Cancelled, (await NextPhaseAsync(FirmwareUpdatePhase.WaitingForLoader)).Phase);
        Assert.Empty(_loaders.Opened);
    }

    [Fact]
    public async Task ThroughTheUser_TimesOut()
    {
        Run(sendEnterLoader: null);
        Assert.Equal(FirmwareUpdatePhase.WaitingForLoader, (await NextPhaseAsync()).Phase);

        var failed = await AfterElapsingAsync(Timeouts.LoaderWait, FirmwareUpdatePhase.WaitingForLoader);
        Assert.Equal(FirmwareUpdatePhase.Failed, failed.Phase);
        Assert.Contains("minutes", failed.Error);
    }

    [Fact]
    public async Task OnceWriting_CannotBeCancelled()
    {
        var run = Run(sendEnterLoader: null, loaderPresent: ("loader", false));

        await UntilAsync(FirmwareUpdatePhase.Restarting);

        Assert.False(run.TryCancel());
    }

    [Fact]
    public async Task AButtonEnteredLoader_HasItsDriveHiddenFirst()
    {
        var run = Run(sendEnterLoader: null, loaderPresent: ("drive", true));

        // The drive's loader is told to come back without its drive, and nothing is written to it.
        await WaitUntilAsync(() => _loaders.Opened.Contains("drive"));
        await WaitUntilAsync(() => _loaders.Pod("drive").Rebooted is not null);
        Assert.Equal((PicobootReboot.TypeBootsel, PicobootReboot.BootselDisableMassStorage), _loaders.Pod("drive").Rebooted);
        Assert.Empty(_loaders.Pod("drive").Log);

        run.OnLoaderArrived("drive-again", composite: true); // ignored: still has its drive
        run.OnLoaderArrived("single", composite: false);

        Assert.Equal(FirmwareUpdatePhase.Restarting, (await UntilAsync(FirmwareUpdatePhase.Restarting)).Phase);
        Assert.NotEmpty(_loaders.Pod("single").Log);
        Assert.DoesNotContain("drive-again", _loaders.Opened);
    }

    [Fact]
    public async Task ThePodComingBackWithTheOldFirmware_IsAFailedUpdate()
    {
        var run = Run(sendEnterLoader: null, loaderPresent: ("loader", false));
        await UntilAsync(FirmwareUpdatePhase.Restarting);

        run.OnPodHandshake(new FirmwareVersion(0, 5, 0));

        var failed = await NextPhaseAsync(FirmwareUpdatePhase.Restarting);
        Assert.Equal(FirmwareUpdatePhase.Failed, failed.Phase);
        Assert.Contains("0.5.0", failed.Error);
    }

    [Fact]
    public async Task ThePodNotComingBack_IsAFailedUpdate()
    {
        Run(sendEnterLoader: null, loaderPresent: ("loader", false));
        await UntilAsync(FirmwareUpdatePhase.Restarting);

        Assert.Equal(FirmwareUpdatePhase.Failed, (await AfterElapsingAsync(Timeouts.Restart, FirmwareUpdatePhase.Restarting)).Phase);
    }

    [Fact]
    public async Task AWriteError_FailsTheUpdate_WithoutARestart()
    {
        _loaders.Configure = pod => pod.FailAtOperation = 2;
        Run(sendEnterLoader: null, loaderPresent: ("loader", false));

        var failed = await UntilAsync(FirmwareUpdatePhase.Restarting);

        Assert.Equal(FirmwareUpdatePhase.Failed, failed.Phase);
        Assert.Null(_loaders.Pod("loader").Rebooted);
    }

    [Fact]
    public async Task Progress_IsReportedWhileWritingAndVerifying()
    {
        Run(sendEnterLoader: null, loaderPresent: ("loader", false));

        var seen = new List<FirmwareUpdateInfo>();
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var info = await _reports.Reader.ReadAsync(guard.Token);
            seen.Add(info);
            if (info.Phase is FirmwareUpdatePhase.Restarting or FirmwareUpdatePhase.Failed)
            {
                break;
            }
        }

        Assert.Contains(seen, i => i.Phase == FirmwareUpdatePhase.Writing && i.Percent > 0);
        Assert.Contains(seen, i => i is { Phase: FirmwareUpdatePhase.Verifying, Percent: 100 });
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private static readonly FactorySetup Setup = new(FakePicoboot.FlashSize, 256 * 1024);

    [Fact]
    public async Task Setup_ErasesEverything_ThenInstallsIntoSlotAWithTheTable()
    {
        var board = _loaders.Pod("loader");
        board.Place(0x30_0000, [0x12, 0x34]);                              // anything in slot B
        board.Place(PodFlashLayout.ProtectedStart + 0x1000, [0x56]);       // settings or blob: a setup clears them too
        board.Place((uint)FakePicoboot.FlashSize - 1, [0x00]);

        var run = Run(null, ("loader", false), Setup);

        var first = await NextPhaseAsync();
        Assert.Equal(FirmwareUpdatePhase.Erasing, first.Phase);
        Assert.Equal(FirmwareUpdatePhase.Restarting, (await UntilAsync(FirmwareUpdatePhase.Restarting)).Phase);

        var image = TestImages.Image(sectors: 3);
        Assert.Equal(PodPartitionTable.Bytes.ToArray(), board.At(0, PodPartitionTable.Bytes.Length));
        Assert.Equal(image, board.At(PodFlashLayout.SlotAOffset, image.Length));
        Assert.DoesNotContain(board.At(PodFlashLayout.SlotAOffset + (uint)image.Length, FakePicoboot.FlashSize - (int)PodFlashLayout.SlotAOffset - image.Length), b => b != 0xFF);
        Assert.Equal((PicobootReboot.TypeFlashUpdate, PodFlashLayout.XipBase + PodFlashLayout.SlotAOffset), board.Rebooted);

        run.OnPodHandshake(new FirmwareVersion(0, 6, 0));
        Assert.Equal(FirmwareUpdatePhase.Done, (await NextPhaseAsync(FirmwareUpdatePhase.Restarting)).Phase);
    }

    [Fact]
    public async Task Setup_ReportsErasingProgressThenWriting()
    {
        Run(null, ("loader", false), Setup);

        var phases = new List<(FirmwareUpdatePhase Phase, int? Percent)>();
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        FirmwareUpdateInfo info;
        do
        {
            info = await _reports.Reader.ReadAsync(guard.Token);
            phases.Add((info.Phase, info.Percent));
        }
        while (info.Phase is not (FirmwareUpdatePhase.Restarting or FirmwareUpdatePhase.Failed));

        var erasing = phases.Where(p => p.Phase == FirmwareUpdatePhase.Erasing).Select(p => p.Percent).ToList();
        Assert.Equal(0, erasing[0]);
        Assert.Equal(100, erasing[^1]);
        var firstWrite = phases.FindIndex(p => p.Phase == FirmwareUpdatePhase.Writing);
        Assert.True(firstWrite > phases.FindLastIndex(p => p.Phase == FirmwareUpdatePhase.Erasing), "writing starts only after erasing ends");
    }

    [Fact]
    public async Task Setup_InterruptedWhileErasing_FailsWithNothingBootableAndNoRestart()
    {
        _loaders.Configure = pod => pod.FailAtOperation = 1; // the bootable range is erased, then the next erase fails
        var board = _loaders.Pod("loader");
        board.Place(0x40_0000, [0x00]);

        Run(null, ("loader", false), Setup);

        var failed = await UntilAsync(FirmwareUpdatePhase.Done);
        Assert.Equal(FirmwareUpdatePhase.Failed, failed.Phase);
        Assert.DoesNotContain(board.At(0, (int)(PodFlashLayout.SlotAOffset + PodFlashLayout.SectorSize)), b => b != 0xFF);
        Assert.Null(board.Rebooted);
    }

    /// <summary>One fake Pod flash per loader path, so a test can see which loader was opened and what it was told.</summary>
    private sealed class FakeLoaders : ILoaderOpener
    {
        private readonly Dictionary<string, FakePicoboot> _pods = [];

        public List<string> Opened { get; } = [];

        public Action<FakePicoboot>? Configure { get; set; }

        public FakePicoboot Pod(string path)
        {
            lock (_pods)
            {
                if (!_pods.TryGetValue(path, out var pod))
                {
                    pod = new FakePicoboot();
                    pod.Place(0, TestImages.Image(sectors: 2)); // a Pod on the single-image layout
                    Configure?.Invoke(pod);
                    _pods.Add(path, pod);
                }

                return pod;
            }
        }

        public Task<IPicoboot> OpenAsync(string devicePath, CancellationToken cancellationToken)
        {
            lock (_pods)
            {
                Opened.Add(devicePath);
            }

            return Task.FromResult<IPicoboot>(Pod(devicePath));
        }
    }
}
