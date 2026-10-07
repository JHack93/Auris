using System.Collections.Concurrent;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Service.Firmware;
using Auris.Service.Orchestration;
using Auris.Service.Pipe;
using Auris.Service.Tests.Firmware;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Auris.Service.Tests.Flows;

/// <summary>
/// docs/root/05-interoperability.md §5.8 — the Pod-setup session: one connection holds the lock from start to stop or disconnect;
/// detection is only the window in which loaders become candidates.
/// </summary>
public class PodSetupFlowTests : IAsyncLifetime
{
    private const string Board = "1122334455667788";
    private const string Other = "8877665544332211";

    private readonly FakeTimeProvider _time = new();
    private readonly Loaders _loaders = new();
    private AurisTestHost _host = null!;
    private EventRecorder _owner = null!;
    private EventRecorder _other = null!;

    public async Task InitializeAsync()
    {
        _host = await AurisTestHost.StartAsync(timeProvider: _time, services: s => s.AddSingleton<ILoaderOpener>(_loaders));
        _owner = _host.AddClient();
        _other = _host.AddClient();
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private void Arrive(string serial)
    {
        _loaders.Add(serial);
        _host.Services.GetRequiredService<IOrchestratorInbox>().Post(new LoaderArrived(serial, Loaders.PathOf(serial), Composite: false));
    }

    private void Depart(string serial) =>
        _host.Services.GetRequiredService<IOrchestratorInbox>().Post(new LoaderDeparted(Loaders.PathOf(serial)));

    private Task<JsonElement> DetectionAsync(EventRecorder client, string state, Func<JsonElement, bool>? candidates = null, int after = 0) =>
        client.WaitForDataAsync(
            PipeEventNames.PodDetectionChanged,
            d => d.GetProperty("state").GetString() == state && (candidates is null || candidates(d.GetProperty("candidates"))),
            after);

    private static bool Has(JsonElement candidates, string serial) =>
        candidates.EnumerateArray().Any(c => c.GetProperty("serial").GetString() == serial);

    [Fact]
    public async Task Start_ListsLoadersAlreadyPresent_ReadForTheirFlash()
    {
        Arrive(Board);
        await _host.RunOkAsync("list-pods"); // the arrival has been handled

        await _host.RunOkAsync("start-pod-detection", _owner.AsCaller());

        var info = await DetectionAsync(_owner, "detecting", c => Has(c, Board));
        var candidate = Assert.Single(info.GetProperty("candidates").EnumerateArray());
        Assert.Equal(16L * 1024 * 1024, candidate.GetProperty("flashSizeBytes").GetInt64());
        Assert.False(candidate.GetProperty("isKnownPod").GetBoolean());
        Assert.False(candidate.GetProperty("inUse").GetBoolean());
    }

    [Fact]
    public async Task ASecondConnectionIsRefused_AndHearsNothing()
    {
        await _host.RunOkAsync("start-pod-detection", _owner.AsCaller());

        var refused = await _host.RunAsync("start-pod-detection", _other.AsCaller());

        Assert.Equal(CommandStatus.Conflict, refused.Status);
        Arrive(Board);
        await DetectionAsync(_owner, "detecting", c => Has(c, Board));
        Assert.Empty(_other.All(PipeEventNames.PodDetectionChanged));
    }

    [Fact]
    public async Task AfterTheTimeout_NoNewCandidates_ButDeparturesStillCount_AndTheLockIsKept()
    {
        Arrive(Board);
        await _host.RunOkAsync("list-pods");
        await _host.RunOkAsync("start-pod-detection", _owner.AsCaller());
        await DetectionAsync(_owner, "detecting", c => Has(c, Board));

        _time.Advance(TimeSpan.FromMinutes(2));
        await DetectionAsync(_owner, "timed-out");

        var mark = _owner.Mark();
        Arrive(Other);
        Depart(Board);
        await DetectionAsync(_owner, "timed-out", c => c.GetArrayLength() == 0, mark);
        Assert.DoesNotContain(_owner.All(PipeEventNames.PodDetectionChanged, mark), e => Has(e.GetProperty("data").GetProperty("candidates"), Other));

        Assert.Equal(CommandStatus.Conflict, (await _host.RunAsync("start-pod-detection", _other.AsCaller())).Status);
    }

    [Fact]
    public async Task TheOwnerRestarting_ReopensDetection()
    {
        await _host.RunOkAsync("start-pod-detection", _owner.AsCaller());
        _time.Advance(TimeSpan.FromMinutes(2));
        await DetectionAsync(_owner, "timed-out");

        Arrive(Other);
        await _host.RunOkAsync("start-pod-detection", _owner.AsCaller());

        await DetectionAsync(_owner, "detecting", c => Has(c, Other));
    }

    [Fact]
    public async Task StopReleasesTheLock()
    {
        await _host.RunOkAsync("start-pod-detection", _owner.AsCaller());

        await _host.RunOkAsync("stop-pod-detection", _owner.AsCaller());

        await DetectionAsync(_owner, "ended");
        await _host.RunOkAsync("start-pod-detection", _other.AsCaller());
    }

    [Fact]
    public async Task TheOwnerDisconnecting_ReleasesTheLock()
    {
        await _host.RunOkAsync("start-pod-detection", _owner.AsCaller());

        _host.Services.GetRequiredService<UiPipeRegistry>().Unregister(_owner.Id);
        await _host.RunOkAsync("list-pods"); // the disconnect has been handled

        await _host.RunOkAsync("start-pod-detection", _other.AsCaller());
    }

    [Fact]
    public async Task ABoardWithTooLittleFlash_IsNotListed()
    {
        _loaders.Add(Other);
        _loaders.Flash(Other).ChipInfo = new(1, 4L * 1024 * 1024);
        await _host.RunOkAsync("start-pod-detection", _owner.AsCaller());
        Arrive(Other);
        await _loaders.OpenedAsync(Other); // its read is posted right after; the board below arrives behind it
        Arrive(Board);

        await DetectionAsync(_owner, "detecting", c => Has(c, Board));
        Assert.DoesNotContain(_owner.All(PipeEventNames.PodDetectionChanged), e => Has(e.GetProperty("data").GetProperty("candidates"), Other));
    }

    [Fact]
    public async Task ABoardHeldByAnotherProgram_IsListedAsInUse_AndCannotBeSetUp()
    {
        _loaders.InUse.Add(Board);
        Arrive(Board);
        await _host.RunOkAsync("start-pod-detection", _owner.AsCaller());

        var info = await DetectionAsync(_owner, "detecting", c => Has(c, Board));
        var candidate = Assert.Single(info.GetProperty("candidates").EnumerateArray());
        Assert.True(candidate.GetProperty("inUse").GetBoolean());
        Assert.False(candidate.TryGetProperty("flashSizeBytes", out _));

        using var image = new TempImage();
        Assert.Equal(CommandStatus.Conflict, (await _host.RunAsync($"setup-pod --serial {Board} --path \"{image.Path}\" --version 0.6.0", _owner.AsCaller())).Status);
    }

    [Fact]
    public async Task SetupIsRefused_OutsideTheSession_AndForABoardThatIsNotACandidate()
    {
        using var image = new TempImage();
        Arrive(Board);
        await _host.RunOkAsync("start-pod-detection", _owner.AsCaller());
        await DetectionAsync(_owner, "detecting", c => Has(c, Board));

        Assert.Equal(CommandStatus.Conflict, (await _host.RunAsync($"setup-pod --serial {Board} --path \"{image.Path}\" --version 0.6.0", _other.AsCaller())).Status);
        Assert.Equal(CommandStatus.NotFound, (await _host.RunAsync($"setup-pod --serial {Other} --path \"{image.Path}\" --version 0.6.0", _owner.AsCaller())).Status);

        Depart(Board);
        await DetectionAsync(_owner, "detecting", c => c.GetArrayLength() == 0);
        Assert.Equal(CommandStatus.NotFound, (await _host.RunAsync($"setup-pod --serial {Board} --path \"{image.Path}\" --version 0.6.0", _owner.AsCaller())).Status);
    }

    private async Task SetUpBoardAsync(TempImage image)
    {
        Arrive(Board);
        await _host.RunOkAsync("start-pod-detection", _owner.AsCaller());
        await DetectionAsync(_owner, "detecting", c => Has(c, Board));

        await _host.RunOkAsync($"setup-pod --serial {Board} --path \"{image.Path}\" --version 0.6.0", _owner.AsCaller());
        await DetectionAsync(_owner, "setting-up");
        await _owner.WaitForDataAsync(PipeEventNames.FirmwareUpdateChanged, d => d.GetProperty("phase").GetString() == "erasing");
        await _owner.WaitForDataAsync(PipeEventNames.FirmwareUpdateChanged, d => d.GetProperty("phase").GetString() == "restarting");
    }

    /// <summary>No real board comes back in these tests: the restart wait runs out and the setup fails, which ends it.</summary>
    private async Task UntilTheSetupEndsAsync()
    {
        for (var round = 0; !_owner.All(PipeEventNames.FirmwareUpdateChanged).Any(e => e.GetProperty("data").GetProperty("phase").GetString() == "failed"); round++)
        {
            Assert.True(round < 100, "the setup never ended");
            _time.Advance(TimeSpan.FromSeconds(5));
            await _host.RunOkAsync("list-pods");
        }
    }

    [Fact]
    public async Task ASetup_ErasesAndInstalls_AndItsEndReleasesTheLock()
    {
        using var image = new TempImage();
        await SetUpBoardAsync(image);
        Assert.Equal(CommandStatus.Conflict, (await _host.RunAsync("start-pod-detection", _other.AsCaller())).Status); // held while it runs

        await UntilTheSetupEndsAsync();

        await DetectionAsync(_owner, "ended");
        var board = _loaders.Flash(Board);
        Assert.Equal(PodPartitionTable.Bytes.ToArray(), board.At(0, PodPartitionTable.Bytes.Length));
        await _host.RunOkAsync("start-pod-detection", _other.AsCaller());
    }

    [Fact]
    public async Task ListFirmwareUpdates_GivesARunningOnesLastReport_AndDropsItOnceItEnds()
    {
        using var image = new TempImage();
        await SetUpBoardAsync(image);

        var running = Assert.IsAssignableFrom<IReadOnlyList<FirmwareUpdateInfo>>((await _host.RunOkAsync("list-firmware-updates")).Data);
        var update = Assert.Single(running);
        Assert.Equal(Board, update.Serial);
        Assert.Equal(FirmwareUpdatePhase.Restarting, update.Phase);

        await UntilTheSetupEndsAsync();

        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<FirmwareUpdateInfo>>((await _host.RunOkAsync("list-firmware-updates")).Data));
    }

    [Fact]
    public async Task AStopDuringASetup_DoesNotReleaseTheLockBeforeTheSetupEnds()
    {
        using var image = new TempImage();
        await SetUpBoardAsync(image);

        await _host.RunOkAsync("stop-pod-detection", _owner.AsCaller());

        Assert.Equal(CommandStatus.Conflict, (await _host.RunAsync("start-pod-detection", _other.AsCaller())).Status);
        Assert.DoesNotContain(_owner.All(PipeEventNames.PodDetectionChanged), e => e.GetProperty("data").GetProperty("state").GetString() == "ended");
        await UntilTheSetupEndsAsync();
        await DetectionAsync(_owner, "ended");
    }

    /// <summary>One fake board per serial; a serial in <see cref="InUse"/> cannot be opened, as when another program holds it.</summary>
    private sealed class Loaders : ILoaderOpener
    {
        private readonly ConcurrentDictionary<string, FakePicoboot> _boards = new();

        public ConcurrentBag<string> InUse { get; } = [];

        private readonly ConcurrentDictionary<string, TaskCompletionSource> _opened = new();

        public Task OpenedAsync(string serial) =>
            _opened.GetOrAdd(serial, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(TimeSpan.FromSeconds(5));

        public static string PathOf(string serial) => $@"\\?\usb#vid_2e8a&pid_000f#{serial}#loader";

        public void Add(string serial) => _boards.GetOrAdd(serial, _ => new FakePicoboot());

        public FakePicoboot Flash(string serial) => _boards[serial];

        public Task<IPicoboot> OpenAsync(string devicePath, CancellationToken cancellationToken)
        {
            var serial = _boards.Keys.Single(s => devicePath == PathOf(s));
            _opened.GetOrAdd(serial, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
            if (InUse.Contains(serial))
            {
                throw new IOException("in use");
            }

            return Task.FromResult<IPicoboot>(_boards[serial]);
        }
    }

    private sealed class TempImage : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"auris-setup-{Guid.NewGuid():N}.uf2");

        public TempImage() => File.WriteAllBytes(Path, TestImages.Uf2(TestImages.Image(sectors: 3)));

        public void Dispose() => File.Delete(Path);
    }
}
