using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;

namespace Auris.Service.Tests.Flows;

/// <summary>
/// `reconnect-pod` (docs/service/14-open-items.md §14, docs/service/16-pod-protocol.md §16.2): a HandshakeRequest re-sent on the transport already
/// attached, so a Pod that concluded Service was gone can be brought back without a replug.
/// </summary>
public class ReconnectPodTests
{
    private static async Task<(AurisTestHost Host, SimulatedPodDevice Pod)> StartPairedAsync(bool autoHandshake = true)
    {
        SimulatedPodDevice pod = null!;
        var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1", autoHandshake: autoHandshake);
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });

        if (!autoHandshake)
        {
            await pod.NextAsync<HandshakeRequest>();
            pod.SendHandshake();
        }

        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Orphaned);
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Paired);
        await WaitForStateSyncAsync(pod, Sync.Operational);
        Drain(pod);
        return (host, pod);
    }

    /// <summary>The next StateSync carrying <paramref name="flags"/>, skipping any that report an intermediate state.</summary>
    private static async Task<StateSync> WaitForStateSyncAsync(SimulatedPodDevice pod, StateSyncFlags flags)
    {
        while (true)
        {
            var sync = await pod.NextStateSyncAsync();
            if (sync.Flags == flags)
            {
                return sync;
            }
        }
    }

    /// <summary>Discards everything the Pod has received so far, so a test reads only what follows its own action.</summary>
    private static void Drain(SimulatedPodDevice pod)
    {
        while (pod.TryTake<HandshakeRequest>(out _)) { }
        while (pod.TryTake<PodName>(out _)) { }
        while (pod.TryTake<AudioName>(out _)) { }
        while (pod.TryTake<StateSync>(out _)) { }
    }

    [Fact]
    public async Task Reconnect_RestartsTheHandshake_AndBringsThePairBackAsOnArrival()
    {
        var (host, pod) = await StartPairedAsync();
        await using var owned = host;
        var mark = host.Events.Mark();

        await host.RunOkAsync("reconnect-pod --serial POD-1");

        // The same opening a fresh transport gets, on the one already attached (docs/service/16-pod-protocol.md §16.2).
        await pod.NextAsync<HandshakeRequest>();
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Handshaking, mark);
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Paired, mark);

        // Live again: everything a new session is sent, in the same order — name, card name, then the state (docs/service/16-pod-protocol.md §16.7).
        await pod.NextAsync<PodName>();
        await pod.NextAsync<AudioName>();
        var sync = await WaitForStateSyncAsync(pod, Sync.Operational);
        Sync.AssertVolume(0.5f, sync);
    }

    [Fact]
    public async Task FramesTheOldSessionStillSends_AreDroppedUntilThePodAnswers()
    {
        var (host, pod) = await StartPairedAsync(autoHandshake: false);
        await using var owned = host;
        var mark = host.Events.Mark();

        await host.RunOkAsync("reconnect-pod --serial POD-1");
        await pod.NextAsync<HandshakeRequest>();
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Handshaking, mark);

        // A gesture already on its way from the session the Pod is leaving: it must not move the endpoint.
        pod.BeginChange();
        pod.TouchVolume(0.9f);
        pod.EndChange();

        pod.SendHandshake();
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Paired, mark);

        // The resync that makes it live reads the endpoint back: still at its old volume.
        Sync.AssertVolume(0.5f, await WaitForStateSyncAsync(pod, Sync.Operational));
    }

    [Fact]
    public async Task Reconnect_IsRefused_ForAPodThatIsNotConnected()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"));
        await host.RunOkAsync("set-name --serial POD-1 --name Kept"); // survives absence (docs/service/06-entity-lifecycle.md §6.1), so it is still listed
        host.Pods.Unplug("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);

        var result = await host.RunAsync("reconnect-pod --serial POD-1");

        Assert.Equal(CommandStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task Reconnect_IsRefused_WhileAHandshakeIsAlreadyUnderway()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-1", autoHandshake: false));
        await pod.NextAsync<HandshakeRequest>();
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Handshaking);

        var result = await host.RunAsync("reconnect-pod --serial POD-1");

        Assert.Equal(CommandStatus.Conflict, result.Status);
        Assert.False(pod.TryTake<HandshakeRequest>(out _)); // nothing was sent
    }

    [Fact]
    public async Task PodsOwnReconnectRequest_RestartsTheHandshake_LikeTheCommand()
    {
        var (host, pod) = await StartPairedAsync();
        await using var owned = host;
        var mark = host.Events.Mark();

        // docs/service/16-pod-protocol.md §16.5: the Pod's ReconnectRequest does what reconnect-pod does.
        pod.RequestReconnect();

        await pod.NextAsync<HandshakeRequest>();
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Handshaking, mark);
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Paired, mark);
        await pod.NextAsync<PodName>();
        await pod.NextAsync<AudioName>();
        Sync.AssertVolume(0.5f, await WaitForStateSyncAsync(pod, Sync.Operational));
    }

    [Fact]
    public async Task ReconnectRequest_WhileHandshaking_DoesNotRestartItAgain()
    {
        var (host, pod) = await StartPairedAsync(autoHandshake: false);
        await using var owned = host;
        var mark = host.Events.Mark();

        pod.RequestReconnect();
        await pod.NextAsync<HandshakeRequest>();
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Handshaking, mark);

        // A second request (say, a tap) before the Pod answers is a pre-handshake frame: dropped.
        pod.RequestReconnect();
        pod.SendHandshake();
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Paired, mark);
        await WaitForStateSyncAsync(pod, Sync.Operational);

        Assert.False(pod.TryTake<HandshakeRequest>(out _));
    }

    [Fact]
    public async Task Reconnect_IsRefused_ForAnUnknownPod()
    {
        await using var host = await AurisTestHost.StartAsync(_ => { });

        Assert.Equal(CommandStatus.NotFound, (await host.RunAsync("reconnect-pod --serial NOPE")).Status);
    }
}
