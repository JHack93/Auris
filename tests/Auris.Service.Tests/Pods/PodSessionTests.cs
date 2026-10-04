using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.Time.Testing;

namespace Auris.Service.Tests.Pods;

/// <summary>docs/service/03-macro-architecture.md §3.4, docs/service/06-entity-lifecycle.md §6.2, docs/service/10-security.md §10.4, docs/service/16-pod-protocol.md §16.2 — a PodLink session: handshake, compatibility, soft errors.</summary>
public class PodSessionTests
{
    [Fact]
    public async Task EveryFreshTransport_StartsWithHandshakeRequest()
    {
        SimulatedPodDevice first = null!;
        await using var host = await AurisTestHost.StartAsync(h => first = h.Pods.PlugIn("POD-1")); // bootstrap enumeration
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Orphaned);
        await host.RunOkAsync("set-name --serial POD-1 --name Kept");
        Assert.Equal(ControlMessageId.HandshakeRequest, first.ReceivedIds[0]);

        host.Pods.Unplug("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);

        var mark = host.Events.Mark();
        var second = host.Pods.PlugIn("POD-1"); // live arrival: same rule, no separate code path
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Orphaned, mark);
        Assert.Equal(ControlMessageId.HandshakeRequest, second.ReceivedIds[0]);
    }

    [Fact]
    public async Task Handshake_SurfacesProtocolAndFirmwareVersion()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1", firmwareVersion: new FirmwareVersion(1, 2, 3)));

        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Orphaned);
        var info = await host.GetPodAsync("POD-1");
        Assert.Equal(ProtocolInfo.Version, info.ProtocolVersion);
        Assert.Equal("1.2.3", info.FirmwareVersion);
    }

    [Fact]
    public async Task IncompatiblePod_IsToldTheExpectedVersion_AndIsSentNothingElse()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-OLD", protocolVersion: 99);
            h.Audio.AddEndpoint("mic", "Mic");
        });

        var rejected = await pod.NextAsync<HandshakeRejected>();
        Assert.Equal(ProtocolInfo.Version, rejected.ExpectedProtocolVersion);
        await host.Events.WaitForPodStatusAsync("POD-OLD", PodStatus.Incompatible);

        await host.RunOkAsync("pair --serial POD-OLD --endpoint mic");
        var pair = (PairStateInfo)(await host.RunOkAsync("pair-status --serial POD-OLD")).Data!; // pair loop has run
        Assert.Equal(PairChannelState.Suspended, pair.ChannelState);
        Assert.Equal([ControlMessageId.HandshakeRequest, ControlMessageId.HandshakeRejected], pod.ReceivedIds);
    }

    [Fact]
    public async Task HandshakeWithAFutureLayout_IsStillRejectedByVersion_NotTreatedAsMalformed()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-NEXT", autoHandshake: false));
        await pod.NextAsync<HandshakeRequest>();

        const ushort next = ProtocolInfo.Version + 1;
        pod.SendRaw([0x81, (byte)next, next >> 8, 3, 0, 0, 0xAA, 0xBB]); // the next version, fields appended after the pinned prefix

        Assert.Equal(ProtocolInfo.Version, (await pod.NextAsync<HandshakeRejected>()).ExpectedProtocolVersion);
        await host.Events.WaitForPodStatusAsync("POD-NEXT", PodStatus.Incompatible);
    }

    [Fact]
    public async Task HandshakeTimeout_ComesFromTheTransport_AndALateHandshakeRecovers()
    {
        var time = new FakeTimeProvider();
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(
            h => pod = h.Pods.PlugIn("POD-SLOW", autoHandshake: false, handshakeTimeout: TimeSpan.FromSeconds(30)),
            timeProvider: time);
        await pod.NextAsync<HandshakeRequest>(); // the session's deadline is armed from here

        time.Advance(TimeSpan.FromSeconds(5)); // past the host-wide Pod:HandshakeTimeout (3 s), not past the transport's own
        Assert.Equal(PodStatus.Handshaking, (await host.GetPodAsync("POD-SLOW")).Status);

        time.Advance(TimeSpan.FromSeconds(26));
        await host.Events.WaitForPodStatusAsync("POD-SLOW", PodStatus.Warning);

        var mark = host.Events.Mark();
        pod.SendHandshake();
        await host.Events.WaitForPodStatusAsync("POD-SLOW", PodStatus.Orphaned, mark);
        Assert.Equal(StateSyncFlags.None, (await pod.NextStateSyncAsync()).Flags);
    }

    [Fact]
    public async Task MalformedHandshake_ForTheCurrentVersion_IsAWarning_AndNeverLive()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-1", autoHandshake: false));
        await pod.NextAsync<HandshakeRequest>();

        pod.SendRaw([0x81, (byte)ProtocolInfo.Version, ProtocolInfo.Version >> 8, 0x01]); // current version, two firmware bytes short

        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Warning);
        Assert.False(pod.TryTakeStateSync(out _));
    }

    [Fact]
    public async Task TouchInputBeforeTheHandshake_IsIgnored()
    {
        SimulatedPodDevice pod = null!;
        SimulatedAudioEndpoint mic = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1", autoHandshake: false);
            mic = h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });
        await pod.NextAsync<HandshakeRequest>();
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");

        pod.BeginChange();
        pod.TouchVolume(0.9f);
        pod.EndChange();
        pod.SendHandshake();

        // Same read loop, so the touches were dropped (docs/service/16-pod-protocol.md §16.2) before the Handshake made the Pod live.
        Assert.Equal(Flows.Sync.Operational, (await pod.NextStateSyncAsync()).Flags);
        Assert.Equal(0.5f, mic.State.Volume);
    }

    /// <summary>
    /// docs/service/16-pod-protocol.md §16.2 — a frame the endpoint hardware still held when the previous Service died lands on the next session, even
    /// ahead of its <c>HandshakeRequest</c>. Dropping it must cost the fresh session nothing, including its state: a
    /// dead session's leftovers, well-formed or not, must never be the thing that reports this Pod as faulty.
    /// </summary>
    [Fact]
    public async Task OrphanFramesFromADeadSession_ArrivingBeforeTheHandshake_AreDroppedWithoutAWarning()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-1", autoHandshake: false));
        await pod.NextAsync<HandshakeRequest>();

        pod.SendRaw([0x82, 0x10]); // VolumeChanged one byte short — a Warning at any other point in the session
        pod.SendRaw([0x7E]);       // unknown ID — likewise
        pod.RequestResync();       // well-formed and legal, but belongs to a session that is over
        pod.SendHandshake();

        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Orphaned);
        Assert.Equal(PodStatus.Orphaned, (await host.GetPodAsync("POD-1")).Status);
    }

    /// <summary>docs/service/16-pod-protocol.md §16.6 — a legal Pod→Service message. An orphan has no pair to answer it, but it is not a soft error.</summary>
    [Fact]
    public async Task ResyncRequest_FromAnOrphanPod_IsNotAWarning()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-1"));
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Orphaned);

        pod.RequestResync();
        await host.RunOkAsync("set-name --serial POD-1 --name Kept"); // round-trips the read loop's own mailbox

        Assert.Equal(PodStatus.Orphaned, (await host.GetPodAsync("POD-1")).Status);
    }

    [Theory]
    [InlineData(new byte[] { 0x02, 0x00, 0x00, 0x00, 0x00 })] // a Service→Pod message sent by the Pod
    [InlineData(new byte[] { 0x82, 0x10 })]                   // VolumeChanged one byte short
    [InlineData(new byte[] { 0x84, 0x00 })]                   // ChangeStart with a payload
    [InlineData(new byte[] { 0x7E })]                         // unknown ID
    public async Task InvalidTraffic_PutsOnlyThatPodInWarning(byte[] frame)
    {
        SimulatedPodDevice bad = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            bad = h.Pods.PlugIn("BAD");
            h.Pods.PlugIn("GOOD");
        });
        await host.Events.WaitForPodStatusAsync("BAD", PodStatus.Orphaned);
        await host.Events.WaitForPodStatusAsync("GOOD", PodStatus.Orphaned); // else the final check can race GOOD's handshake

        bad.SendRaw(frame);

        await host.Events.WaitForPodStatusAsync("BAD", PodStatus.Warning);
        Assert.Equal(PodStatus.Orphaned, (await host.GetPodAsync("GOOD")).Status);
    }

    [Fact]
    public async Task OversizedFrame_IsAWarning()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-1"));
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Orphaned);

        var oversized = new byte[ProtocolInfo.MaxFrameSize + 10];
        oversized[0] = (byte)ControlMessageId.VolumeChanged;
        pod.SendRaw(oversized);

        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Warning);
    }
}
