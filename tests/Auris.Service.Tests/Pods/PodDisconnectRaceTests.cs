using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Simulation;
using Auris.Service.Tests.Flows;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.Time.Testing;

namespace Auris.Service.Tests.Pods;

/// <summary>
/// docs/clipboard/pod-disconnect-race-tests.md — a Pod disconnecting while something is in flight: mid-handshake,
/// mid-change-bracket, and racing a send. The existing lifecycle tests only disconnect a Pod that is idle or settled.
/// The fourth item there (an overlapped WinUSB transfer completing after CancelIoEx) needs real hardware or a lower
/// seam than the tests have, and stays on the bring-up checklist.
/// </summary>
public class PodDisconnectRaceTests
{
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ChangeTimeout = TimeSpan.FromSeconds(1); // AurisTestHost seeds change-timeout-ms=1000

    private static bool Near(float a, float b) => Math.Abs(a - b) < 0.001f;

    // ---------------------------------------------------------------- mid-handshake

    [Fact]
    public async Task DisconnectMidHandshake_EndsTheSession_AndTheExpiringTimerDoesNotResurrectIt()
    {
        var time = new FakeTimeProvider();
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(
            h => pod = h.Pods.PlugIn("POD-1", autoHandshake: false, handshakeTimeout: HandshakeTimeout),
            timeProvider: time);
        await pod.NextAsync<HandshakeRequest>();
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Handshaking);

        // The race the checklist names: the transport drops at the instant the handshake deadline passes.
        host.Pods.Unplug("POD-1");
        time.Advance(HandshakeTimeout * 2);

        await host.Events.WaitForAsync(PipeEventNames.PodRemoved, d => d.GetProperty("id").GetString() == "POD-1");
        var mark = host.Events.Mark();

        // Sync point: a later Pod's whole session is processed after anything the dead one could still have produced.
        host.Pods.PlugIn("POD-2");
        await host.Events.WaitForPodStatusAsync("POD-2", PodStatus.Orphaned, mark);

        Assert.DoesNotContain(host.Events.All(PipeEventNames.PodChanged, mark), e => e.GetProperty("data").GetProperty("serial").GetString() == "POD-1");
        Assert.DoesNotContain((PodInfo[])(await host.RunOkAsync("list-pods")).Data!, p => p.Serial == "POD-1");
    }

    [Fact]
    public async Task DisconnectMidHandshake_OfAKnownPod_LeavesItDisconnected_AndAReplugStartsClean()
    {
        var time = new FakeTimeProvider();
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"), timeProvider: time);
        await host.RunOkAsync("set-name --serial POD-1 --name Kept"); // §6.1: survives absence
        host.Pods.Unplug("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);

        var mute = host.Pods.PlugIn("POD-1", autoHandshake: false, handshakeTimeout: HandshakeTimeout);
        await mute.NextAsync<HandshakeRequest>();
        var mark = host.Events.Mark();
        host.Pods.Unplug("POD-1");
        time.Advance(HandshakeTimeout * 2);
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected, mark);

        mark = host.Events.Mark();
        var replugged = host.Pods.PlugIn("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Orphaned, mark);

        var info = await host.GetPodAsync("POD-1");
        Assert.Null(info.StatusDetail); // nothing of the dead session's verdict carries over (§21)
        Assert.Equal(StateSyncFlags.None, (await replugged.NextStateSyncAsync()).Flags);
        Assert.DoesNotContain(host.Events.All(PipeEventNames.PodChanged, mark),
            e => e.GetProperty("data").GetProperty("status").GetString() == "warning");
    }

    // ---------------------------------------------------------------- mid-change-bracket

    /// <summary>
    /// The checklist's second item: suppression and its timer are torn down with the Pod, nothing is left reporting a
    /// change in progress, and a reconnected Pod is answered at once rather than filtered as a mid-gesture echo.
    /// </summary>
    [Fact]
    public async Task DisconnectMidBracket_TearsDownSuppression_AndTheReconnectedPodIsAnsweredAtOnce()
    {
        var time = new FakeTimeProvider();
        SimulatedPodDevice pod = null!;
        SimulatedAudioEndpoint mic = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            mic = h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        }, timeProvider: time);
        await pod.NextStateSyncAsync();
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await pod.NextStateSyncAsync();

        var mark = host.Events.Mark();
        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.3f));
        await host.Events.WaitForAsync(PipeEventNames.PairChanged, d => d.GetProperty("isChangeInProgress").GetBoolean(), mark);

        mark = host.Events.Mark();
        host.Pods.Unplug("POD-1"); // no ChangeEnd, ever
        var suspended = await host.Events.WaitForDataAsync(PipeEventNames.PairChanged, d => !d.GetProperty("podLive").GetBoolean(), mark);
        Assert.False(suspended.GetProperty("isChangeInProgress").GetBoolean());

        // The bracket's timer, had it survived, would fire into a pair with nothing to close.
        time.Advance(ChangeTimeout * 3);
        var status = (PairStateInfo)(await host.RunOkAsync("pair-status --serial POD-1")).Data!;
        Assert.False(status.IsChangeInProgress);
        Assert.Equal(PairChannelState.Suspended, status.ChannelState);

        // An external change while the Pod is away...
        mic.SimulateExternalChange(volume: 0.7f);
        var replugged = host.Pods.PlugIn("POD-1");

        // ...is what the reconnected Pod is shown straight away: nothing is waiting for a ChangeEnd that will never come.
        var sync = await replugged.NextStateSyncAsync();
        Assert.Equal(Sync.Operational, sync.Flags);
        Sync.AssertVolume(0.7f, sync);

        mic.SimulateExternalChange(volume: 0.2f);
        Sync.AssertVolume(0.2f, await replugged.NextStateSyncAsync());
    }

    [Fact]
    public async Task DisconnectMidBracket_ThenAStrayChangeEndFromTheNewSession_IsHarmless()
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
        await pod.NextStateSyncAsync();
        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.3f));

        host.Pods.Unplug("POD-1");
        var replugged = host.Pods.PlugIn("POD-1");
        Assert.Equal(Sync.Operational, (await replugged.NextStateSyncAsync()).Flags);

        // The firmware force-closes a bracket it lost track of (src/Auris.Pod/CLAUDE.md §2.7). Service no longer has one.
        replugged.EndChange();
        replugged.BeginChange();
        replugged.TouchVolume(0.6f);
        replugged.EndChange();

        await mic.WaitForStateAsync(s => Near(s.Volume, 0.6f));
        Sync.AssertVolume(0.6f, await replugged.NextStateSyncAsync());
    }

    // ---------------------------------------------------------------- racing a send

    /// <summary>
    /// The checklist's third item. A StateSync (from an external change) and an AudioName (from a rename) are both
    /// produced at the moment the transport goes away. Repeated, because the window is timing-dependent: any single
    /// run may land on either side of it, and what matters is that no ordering breaks anything.
    /// </summary>
    [Fact]
    public async Task SendsRacingADisconnect_NeverBreakTheServiceOrTheNextSession()
    {
        SimulatedAudioEndpoint mic = null!;
        await using var host = await AurisTestHost.StartAsync(h => mic = h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f));
        await host.Events.WaitForAsync(PipeEventNames.AudioChanged);

        for (var i = 0; i < 20; i++)
        {
            var pod = host.Pods.PlugIn("POD-1");
            if (i == 0)
            {
                await pod.NextStateSyncAsync();
                await host.RunOkAsync("pair --serial POD-1 --endpoint mic"); // persisted: every later session is paired
            }

            Assert.Equal(Sync.Operational, (await pod.NextStateSyncAsync()).Flags);
            var mark = host.Events.Mark();

            var volume = 0.1f + (i % 8) * 0.1f;
            var rename = host.RunAsync($"set-name --endpoint mic --name Mic{i}");
            mic.SimulateExternalChange(volume: volume);
            host.Pods.Unplug("POD-1");
            Assert.True((await rename).IsOk);

            await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected, mark);
        }

        // Still healthy: the next session is introduced and synced exactly as a first one would be.
        var last = host.Pods.PlugIn("POD-1");
        var name = await last.NextAsync<AudioName>();
        Assert.Equal("Mic19", AudioAlias.ToString(in name.Alias));
        Assert.Equal(Sync.Operational, (await last.NextStateSyncAsync()).Flags);
        await host.RunOkAsync("set-volume --serial POD-1 --level 55");
        Sync.AssertVolume(0.55f, await last.NextStateSyncAsync());
    }

    [Fact]
    public async Task APodCommandRacingADisconnect_IsAnsweredEitherWay_NeverLeftHanging()
    {
        SimulatedAudioEndpoint mic = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            h.Pods.PlugIn("POD-1");
            mic = h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await host.Events.WaitForAsync(PipeEventNames.PairChanged, d => d.GetProperty("channelState").GetString() == "operational");

        var command = host.RunAsync("set-volume --serial POD-1 --level 20");
        host.Pods.Unplug("POD-1");

        // Either it landed while operational or it was refused because the pair had just suspended — never a timeout.
        var result = await command;
        Assert.True(result.IsOk || result.Status == CommandStatus.Conflict, $"{result.Status}: {result.Message}");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);
    }
}
