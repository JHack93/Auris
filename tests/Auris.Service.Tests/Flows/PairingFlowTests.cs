using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Audio;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;

namespace Auris.Service.Tests.Flows;

/// <summary>docs/service/03-macro-architecture.md §3.4–§3.6 (links and pairs), docs/service/04-concurrency.md §4 (arbitration), docs/service/06-entity-lifecycle.md §6.2–§6.5 (states).</summary>
public class PairingFlowTests
{
    private static async Task<(AurisTestHost Host, SimulatedPodDevice Pod, SimulatedAudioEndpoint Mic)> StartPairedAsync(float volume = 0.5f)
    {
        SimulatedPodDevice pod = null!;
        SimulatedAudioEndpoint mic = null!;
        var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            mic = h.Audio.AddEndpoint("mic", "Mic", volume: volume);
        });

        Assert.Equal(StateSyncFlags.None, (await pod.NextStateSyncAsync()).Flags); // orphan first
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");

        var sync = await pod.NextStateSyncAsync();
        Assert.Equal(Sync.Operational, sync.Flags);
        Sync.AssertVolume(volume, sync);
        return (host, pod, mic);
    }

    [Fact]
    public async Task PodTouch_ActuatesEndpoint_AndConfirmationFlowsBack()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.TouchVolume(0.8f);
        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.8f) < 0.001f);
        Sync.AssertVolume(0.8f, await pod.NextStateSyncAsync());

        pod.TouchMute(true);
        await mic.WaitForStateAsync(s => s.Muted);
        Assert.Equal(1, (await pod.NextStateSyncAsync()).Muted);

        await host.Events.WaitForAsync(PipeEventNames.PodChanged, d => d.TryGetProperty("muted", out var m) && m.GetBoolean());
    }

    [Fact]
    public async Task ExternalEndpointChange_IsSyncedToPod()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        mic.SimulateExternalChange(volume: 0.2f);

        Sync.AssertVolume(0.2f, await pod.NextStateSyncAsync());
    }

    [Fact]
    public async Task PipeCommands_ActuateThroughThePair()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        var result = await host.RunOkAsync("set-volume --serial POD-1 --level 35");
        Assert.Equal(0.35, ((PairStateInfo)result.Data!).Volume!.Value, precision: 3);
        Sync.AssertVolume(0.35f, await pod.NextStateSyncAsync());

        await host.RunOkAsync("set-mute --serial POD-1 --state toggle");
        Assert.True(mic.State.Muted);

        Assert.Equal(CommandStatus.InvalidArguments, (await host.RunAsync("set-volume --serial POD-1 --level 140")).Status);
    }

    [Fact]
    public async Task AudioRemoval_SuspendsPair_AndPodIsToldAudioIsUnavailable()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        host.Audio.RemoveEndpoint("mic");

        Assert.Equal(StateSyncFlags.Paired, (await pod.NextStateSyncAsync()).Flags);
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.PairedAudioUnavailable);
        Assert.Equal(0, mic.SubscriberCount); // live subscription only while fully operational (docs/service/06-entity-lifecycle.md §6.4)
        Assert.Equal(CommandStatus.Conflict, (await host.RunAsync("set-volume --serial POD-1 --level 10")).Status);

        var audio = Assert.Single((AudioInfo[])(await host.RunOkAsync("list-audio")).Data!);
        Assert.Equal(AudioStatus.Disconnected, audio.Status);

        host.Audio.AddEndpoint("mic", "Mic", volume: 0.9f);
        var resumed = await pod.NextStateSyncAsync();
        Assert.Equal(Sync.Operational, resumed.Flags);
        Sync.AssertVolume(0.9f, resumed);
    }

    [Fact]
    public async Task PodReconnect_ResumesPairWithFreshSync()
    {
        var (host, _, mic) = await StartPairedAsync();
        await using var owned = host;

        host.Pods.Unplug("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);

        // The pair deactivates its AudioLink on its own loop, which is not the thread that announced the departure:
        // wait for the subscription itself rather than reading the count the instant the event lands.
        await mic.WaitForSubscriberCountAsync(0);

        var mark = host.Events.Mark();
        var replugged = host.Pods.PlugIn("POD-1");
        var sync = await replugged.NextStateSyncAsync();
        Assert.Equal(Sync.Operational, sync.Flags);
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Paired, mark);
        await mic.WaitForSubscriberCountAsync(1);
    }

    /// <summary>
    /// docs/service/03-macro-architecture.md §3.15 — a Pod mid-drag when its association is re-pointed. The tail of that gesture belongs to the endpoint the
    /// user was actually looking at, and must not land on the new one.
    /// </summary>
    [Fact]
    public async Task Repairing_SwallowsInputStillInFlightForThePreviousEndpoint()
    {
        SimulatedPodDevice pod = null!;
        SimulatedAudioEndpoint mic = null!;
        SimulatedAudioEndpoint spk = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            mic = h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
            spk = h.Audio.AddEndpoint("spk", "Speakers", volume: 0.2f, flow: AudioFlow.Render);
        });
        await pod.NextStateSyncAsync();

        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        pod.BeginChange();
        pod.TouchVolume(0.9f);
        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.9f) < 0.001f);

        await host.RunOkAsync("pair --serial POD-1 --endpoint spk");

        // The residue of the gesture aimed at the microphone, arriving after the new pair exists.
        pod.TouchVolume(0.1f);
        pod.EndChange();

        // Round-trip the pair's own mailbox: if either frame had been honoured, it landed before this answers.
        await host.RunOkAsync("pair-status --serial POD-1");
        Assert.Equal(0.2f, spk.State.Volume);
        Assert.Equal(0.9f, mic.State.Volume); // and the microphone keeps what the user actually set

        // The swallow is not permanent: the next genuine bracket drives the new endpoint.
        pod.BeginChange();
        pod.TouchVolume(0.4f);
        await spk.WaitForStateAsync(s => Math.Abs(s.Volume - 0.4f) < 0.001f);
    }

    /// <summary>docs/service/03-macro-architecture.md §3.15 — the Pod is told "paired with nothing" first, so it drops its controls and closes any bracket.</summary>
    [Fact]
    public async Task Repairing_TellsThePodItIsUnpairedBeforeTheNewPairing()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
            h.Audio.AddEndpoint("spk", "Speakers", volume: 0.2f, flow: AudioFlow.Render);
        });
        await pod.NextStateSyncAsync();

        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        Assert.Equal(Sync.Operational, (await pod.NextStateSyncAsync()).Flags);

        await host.RunOkAsync("pair --serial POD-1 --endpoint spk");

        Assert.Equal(StateSyncFlags.None, (await pod.NextStateSyncAsync()).Flags); // controls down first
        var resumed = await pod.NextStateSyncAsync();
        Assert.Equal(Sync.Operational, resumed.Flags);
        Sync.AssertVolume(0.2f, resumed); // then the new endpoint's own value
    }

    /// <summary>A first-ever pairing has no residue to swallow, so unbracketed input is honoured as it always was.</summary>
    [Fact]
    public async Task FirstPairing_DoesNotSwallowAnything()
    {
        SimulatedPodDevice pod = null!;
        SimulatedAudioEndpoint mic = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            mic = h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });
        await pod.NextStateSyncAsync();

        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        pod.TouchVolume(0.7f);

        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.7f) < 0.001f);
    }

    [Fact]
    public async Task Unpair_ReturnsPodToOrphan()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        await host.RunOkAsync("unpair --serial POD-1");

        Assert.Equal(StateSyncFlags.None, (await pod.NextStateSyncAsync()).Flags);
        Assert.Equal(PodStatus.Orphaned, (await host.GetPodAsync("POD-1")).Status);
        Assert.Equal(0, mic.SubscriberCount);

        pod.TouchVolume(0.1f); // orphan touches go nowhere
        Assert.Equal(PodStatus.Orphaned, (await host.GetPodAsync("POD-1")).Status);
        Assert.Equal(0.5f, mic.State.Volume);
    }

    [Fact]
    public async Task ExclusiveEndpointPolicy_RejectsSecondClaimant()
    {
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            h.Pods.PlugIn("POD-A");
            h.Pods.PlugIn("POD-B");
            h.Audio.AddEndpoint("mic", "Mic");
        });

        await host.RunOkAsync("pair --serial POD-A --endpoint mic");
        var rejected = await host.RunAsync("pair --serial POD-B --endpoint mic");

        Assert.Equal(CommandStatus.Conflict, rejected.Status);
        Assert.Equal(PodStatus.Orphaned, (await host.GetPodAsync("POD-B")).Status);
    }

    [Fact]
    public async Task MalformedFrame_PutsOnlyThatPodInWarning()
    {
        SimulatedPodDevice bad = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            bad = h.Pods.PlugIn("BAD");
            h.Pods.PlugIn("GOOD");
        });

        // Only after the handshake: a frame arriving before it is dropped by design (docs/service/16-pod-protocol.md §16.2), not flagged, so sending
        // straight after bootstrap raced BAD's own handshake and occasionally waited for a warning that never comes.
        await host.Events.WaitForPodStatusAsync("BAD", PodStatus.Orphaned);
        // GOOD handshakes independently: under load it can still be Handshaking when BAD's warning lands, so the final
        // assertion would read a status that has not settled yet rather than one the malformed frame touched.
        await host.Events.WaitForPodStatusAsync("GOOD", PodStatus.Orphaned);
        var mark = host.Events.Mark();

        bad.SendRaw([0xFF, 0x00, 0x01]);

        await host.Events.WaitForPodStatusAsync("BAD", PodStatus.Warning, mark);
        Assert.Equal(PodStatus.Orphaned, (await host.GetPodAsync("GOOD")).Status);
    }
}
