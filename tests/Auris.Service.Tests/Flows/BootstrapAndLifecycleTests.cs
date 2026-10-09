using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Persistence;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;

namespace Auris.Service.Tests.Flows;

/// <summary>docs/service/06-entity-lifecycle.md §6 (entity lifecycle), docs/service/07-startup.md §7 (startup), docs/service/08-shutdown.md §8 (shutdown).</summary>
public class BootstrapAndLifecycleTests
{
    [Fact]
    public async Task OrphanPod_IsListedAsOrphan_AndReceivesOrphanStateSync()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-1"));

        var sync = await pod.NextStateSyncAsync();
        Assert.Equal(StateSyncFlags.None, sync.Flags);

        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Orphaned);
        var info = await host.GetPodAsync("POD-1");
        Assert.Equal(PodStatus.Orphaned, info.Status);
        Assert.Equal(ProtocolInfo.Version, info.ProtocolVersion);
    }

    [Fact]
    public async Task IncompatibleFirmware_IsSurfaced_AndNeverActivated()
    {
        await using var host = await AurisTestHost.StartAsync();
        var pod = host.Pods.PlugIn("POD-OLD", protocolVersion: 99);
        var mic = host.Audio.AddEndpoint("mic", "Mic");

        await host.Events.WaitForPodStatusAsync("POD-OLD", PodStatus.Incompatible);
        await host.RunOkAsync("pair --serial POD-OLD --endpoint mic");

        // The association is kept, but a Pod that failed the compatibility check is never activated or synced.
        var pair = (PairStateInfo)(await host.RunOkAsync("pair-status --serial POD-OLD")).Data!;
        Assert.Equal(PairChannelState.Suspended, pair.ChannelState);
        Assert.Equal(0, mic.SubscriberCount);
        Assert.False(pod.TryTakeStateSync(out _));
        Assert.Equal(PodStatus.Incompatible, (await host.GetPodAsync("POD-OLD")).Status);
    }

    /// <summary>docs/root/05-interoperability.md §5.7: the build type comes from the Handshake, and one that does not carry it is Release.</summary>
    [Fact]
    public async Task BuildType_IsReportedFromTheHandshake()
    {
        await using var host = await AurisTestHost.StartAsync();
        host.Pods.PlugIn("POD-DEV", buildType: PodBuildType.DevRelease);
        host.Pods.PlugIn("POD-REL");

        await host.Events.WaitForPodStatusAsync("POD-DEV", PodStatus.Orphaned);
        await host.Events.WaitForPodStatusAsync("POD-REL", PodStatus.Orphaned);
        Assert.Equal(PodBuildType.DevRelease, (await host.GetPodAsync("POD-DEV")).BuildType);
        Assert.Equal(PodBuildType.Release, (await host.GetPodAsync("POD-REL")).BuildType);
    }

    [Theory]
    [InlineData(new byte[] { 0x81, 0x03, 0x00, 0, 7, 0 }, PodBuildType.Release)] // protocol v3: no build type at all
    [InlineData(new byte[] { 0x81, 0x63, 0x00, 1, 0, 0, 0x01, 0xEE }, PodBuildType.DevRelease)] // a later protocol, fields appended
    public async Task BuildType_OfAnIncompatiblePod_IsReadFromItsPinnedOffset(byte[] handshake, PodBuildType expected)
    {
        await using var host = await AurisTestHost.StartAsync();
        var pod = host.Pods.PlugIn("POD-X", autoHandshake: false);
        await pod.NextAsync<HandshakeRequest>();

        pod.SendRaw(handshake);

        await host.Events.WaitForPodStatusAsync("POD-X", PodStatus.Incompatible);
        Assert.Equal(expected, (await host.GetPodAsync("POD-X")).BuildType);
    }

    [Fact]
    public async Task CommandsBeforeBootstrapCompletes_AnswerInitializing()
    {
        var persistence = new GatedPersistence();
        await using var host = await AurisTestHost.StartAsync(persistence: persistence, waitUntilReady: false);

        Assert.Equal(CommandStatus.Initializing, (await host.RunAsync("list-pods")).Status);
        var status = await host.RunOkAsync("status");
        Assert.Equal(ServicePhase.Initializing, ((ServiceStatusInfo)status.Data!).Phase);

        persistence.Release();
        await host.Ready;

        await host.RunOkAsync("list-pods");
    }

    [Fact]
    public async Task PersistedPair_IsReconstructedAtStartup_WithoutAnyCommand()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "auris-tests", Guid.NewGuid().ToString("N"));

        await using (var first = await AurisTestHost.StartAsync(h =>
        {
            h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.25f);
        }, dataDirectory))
        {
            await first.RunOkAsync("pair --serial POD-1 --endpoint mic");
            await first.RunOkAsync("set-name --serial POD-1 --name \"Desk Pod\"");
        }

        Assert.True(File.Exists(Path.Combine(dataDirectory, "state.json")));

        SimulatedPodDevice pod = null!;
        await using var second = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.6f);
        }, dataDirectory);

        var sync = await pod.NextStateSyncAsync();
        Assert.Equal(Sync.Operational, sync.Flags);
        Sync.AssertVolume(0.6f, sync); // live value comes from hardware, never from the file (docs/service/03-macro-architecture.md §3.7)

        await second.Events.WaitForPodStatusAsync("POD-1", PodStatus.Paired);
        var info = await second.GetPodAsync("POD-1");
        Assert.Equal("Desk Pod", info.Name);
        var audio = Assert.Single((AudioInfo[])(await second.RunOkAsync("list-audio")).Data!);
        Assert.Equal(audio.Id, info.PairedAudioId); // the Service audio ID survived the restart (docs/service/17-audio-endpoint-identity.md §17.1)
        Assert.Equal("mic", audio.EndpointId);
    }

    [Fact]
    public async Task PersistedPodWithoutHardware_IsKnownButDisconnected()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "auris-tests", Guid.NewGuid().ToString("N"));
        await using (var first = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"), dataDirectory))
        {
            await first.RunOkAsync("set-name --serial POD-1 --name Kept");
        }

        await using var second = await AurisTestHost.StartAsync(dataDirectory: dataDirectory);

        var info = await second.GetPodAsync("POD-1");
        Assert.Equal(PodStatus.Disconnected, info.Status);
        Assert.False(info.Connected);
    }

    [Fact]
    public async Task EveryHandshakenPod_StaysDisconnected_AndForgetRemovesAnAbsentOne()
    {
        // docs/service/06-entity-lifecycle.md §6.1: saved from the first handshake, configured or not.
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            h.Pods.PlugIn("PLAIN");
            h.Pods.PlugIn("NAMED");
        });
        await host.RunOkAsync("set-name --serial NAMED --name Kept");
        await host.Events.WaitForPodStatusAsync("PLAIN", PodStatus.Orphaned);

        host.Pods.Unplug("PLAIN");
        host.Pods.Unplug("NAMED");

        await host.Events.WaitForPodStatusAsync("PLAIN", PodStatus.Disconnected);
        await host.Events.WaitForPodStatusAsync("NAMED", PodStatus.Disconnected);

        await host.RunOkAsync("forget --serial NAMED");
        await host.RunOkAsync("forget --serial PLAIN");
        Assert.Empty((PodInfo[])(await host.RunOkAsync("list-pods")).Data!);
    }

    [Fact]
    public async Task Shutdown_RejectsLateCommands_AndPersistsState()
    {
        var host = await AurisTestHost.StartAsync(h =>
        {
            h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic");
        });
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");

        await host.StopAsync();

        Assert.Equal(CommandStatus.ShuttingDown, (await host.RunAsync("list-pods")).Status);
        await host.Events.WaitForAsync(PipeEventNames.ServiceStopping);
        Assert.Contains("POD-1", await File.ReadAllTextAsync(Path.Combine(host.DataDirectory, "state.json")));
        await host.DisposeAsync();
    }

    private sealed class GatedPersistence : IPersistenceManager
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _gate.TrySetResult();

        public async Task<PersistedState> LoadAsync(CancellationToken cancellationToken)
        {
            await _gate.Task.WaitAsync(cancellationToken);
            return PersistedState.Empty;
        }

        public Task SaveAsync(PersistedState state, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
