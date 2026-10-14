using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.Time.Testing;

namespace Auris.Service.Tests.Flows;

/// <summary>docs/service/03-macro-architecture.md §3.6 — echo suppression during Pod-driven changes.</summary>
public class EchoSuppressionTests
{
    private static readonly TimeSpan ChangeTimeout = TimeSpan.FromSeconds(1); // AurisTestHost seeds change-timeout-ms=1000 into settings.json

    private static async Task<(AurisTestHost Host, SimulatedPodDevice Pod, SimulatedAudioEndpoint Mic)> StartPairedAsync(TimeProvider? time = null)
    {
        SimulatedPodDevice pod = null!;
        SimulatedAudioEndpoint mic = null!;
        var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            mic = h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        }, timeProvider: time);

        await pod.NextStateSyncAsync();
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        Assert.Equal(Sync.Operational, (await pod.NextStateSyncAsync()).Flags);
        return (host, pod, mic);
    }

    private static bool Near(float a, float b) => Math.Abs(a - b) < 0.001f;

    [Fact]
    public async Task Change_ActuatesLive_SuppressesEchoes_ThenResyncsExactlyOnce()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.BeginChange();
        pod.TouchVolume(0.2f);
        pod.TouchVolume(0.3f);
        pod.TouchVolume(0.4f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.4f)); // every step was actuated live
        pod.EndChange();

        var resync = await pod.NextStateSyncAsync();
        Sync.AssertVolume(0.4f, resync);

        // Probe: the next sync must be the probe itself, proving no echo sync was queued in between.
        mic.SimulateExternalChange(volume: 0.9f);
        Sync.AssertVolume(0.9f, await pod.NextStateSyncAsync());
        Assert.False(pod.TryTakeStateSync(out _));
    }

    [Fact]
    public async Task LateEchoesArrivingAfterChangeEnd_NeverReachThePod()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        mic.HoldNotifications(); // Core Audio notifications are asynchronous: they may trail the whole gesture
        pod.BeginChange();
        pod.TouchVolume(0.3f);
        pod.TouchVolume(0.4f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.4f));
        pod.EndChange();
        Sync.AssertVolume(0.4f, await pod.NextStateSyncAsync());

        mic.ReleaseNotifications(); // echoes of 0.3 and 0.4 arrive only now, after suppression has lifted

        mic.SimulateExternalChange(volume: 0.9f);
        Sync.AssertVolume(0.9f, await pod.NextStateSyncAsync()); // not 0.3 first: a stale echo would have been sent before the probe
    }

    [Fact]
    public async Task ForeignMuteDuringVolumeBracket_IsForwardedAtOnce()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.3f));
        mic.SimulateExternalChange(muted: true);

        var midBracket = await pod.NextStateSyncAsync(); // before ChangeEnd: the Pod keeps its mute, drops its volume
        Assert.Equal(1, midBracket.Muted);

        pod.EndChange();
        var resync = await pod.NextStateSyncAsync();
        Sync.AssertVolume(0.3f, resync);
        Assert.Equal(1, resync.Muted);
    }

    [Fact]
    public async Task ForeignVolumeDuringVolumeBracket_IsHeldForTheResync()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.3f));
        mic.SimulateExternalChange(volume: 0.8f); // the field under the finger: forwarding it would only be dropped
        await AssertHeldAsync(host, pod);

        pod.EndChange();
        Sync.AssertVolume(0.8f, await pod.NextStateSyncAsync()); // the final resync carries it
    }

    [Fact]
    public async Task ForeignVolumeDuringMuteBracket_IsForwardedAtOnce_ForeignMuteIsHeld()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.BeginChange();
        pod.TouchMute(true);
        await mic.WaitForStateAsync(s => s.Muted);
        mic.SimulateExternalChange(muted: false); // the field the bracket edits: held
        await AssertHeldAsync(host, pod);

        mic.SimulateExternalChange(volume: 0.8f);
        Sync.AssertVolume(0.8f, await pod.NextStateSyncAsync());

        pod.EndChange();
        var resync = await pod.NextStateSyncAsync();
        Sync.AssertVolume(0.8f, resync);
        Assert.Equal(0, resync.Muted); // the foreign unmute landed last, and the resync says so
    }

    [Fact]
    public async Task ForeignChangeBeforeTheBracketsFirstValue_IsForwarded()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.BeginChange();
        await WaitChangeInProgressAsync(host);
        mic.SimulateExternalChange(volume: 0.8f); // Service cannot know what the bracket edits yet; the Pod does

        Sync.AssertVolume(0.8f, await pod.NextStateSyncAsync());
    }

    [Fact]
    public async Task OwnEchoDuringBracket_IsNeverForwarded_EvenWhenItCarriesAForeignChange()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        mic.HoldNotifications();
        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.3f));
        mic.SimulateExternalChange(muted: true);
        mic.ReleaseNotifications(); // the Pod's echo first, read with the foreign mute already in it, then the foreign one

        var midBracket = await pod.NextStateSyncAsync(); // exactly one sync: the foreign change's, compared with what the Pod was sent
        Assert.Equal(1, midBracket.Muted);
        await AssertHeldAsync(host, pod);
    }

    [Fact]
    public async Task PipeCommandDuringVolumeBracket_ReachesThePodAsAForeignChange()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.3f));

        await host.RunOkAsync("set-mute --serial POD-1 --state on");
        Assert.Equal(1, (await pod.NextStateSyncAsync()).Muted);

        await host.RunOkAsync("set-volume --serial POD-1 --level 90");
        await AssertHeldAsync(host, pod); // the volume is the bracket's own field
    }

    /// <summary>Nothing reached the Pod: a probe made after a round-trip through the pair's loop is the next sync.</summary>
    private static async Task AssertHeldAsync(AurisTestHost host, SimulatedPodDevice pod)
    {
        await ChangeInProgressAsync(host); // the pair's mailbox has drained up to here
        Assert.False(pod.TryTakeStateSync(out _));
    }

    private static async Task WaitChangeInProgressAsync(AurisTestHost host)
    {
        while (!await ChangeInProgressAsync(host))
        {
            await Task.Yield();
        }
    }

    [Fact]
    public async Task LostChangeEnd_EndsOnSlidingTimeoutFromLastPacket()
    {
        var time = new FakeTimeProvider();
        var (host, pod, mic) = await StartPairedAsync(time);
        await using var owned = host;

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.3f));

        time.Advance(ChangeTimeout * 0.7);
        pod.TouchVolume(0.4f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.4f));

        // 1.4× timeout since ChangeStart, but only 0.7× since the last packet: still suppressing.
        time.Advance(ChangeTimeout * 0.7);
        Assert.True(await ChangeInProgressAsync(host));

        time.Advance(ChangeTimeout * 0.4);
        Assert.False(await ChangeInProgressAsync(host));

        Sync.AssertVolume(0.4f, await pod.NextStateSyncAsync());
    }

#if AURIS_DEV_TOOLS
    // change-timeout-ms is one of Service's own calibrations, editable only where the dev surface exists (docs/service/18-release-variants.md §18.2);
    // a normal release runs on its shipped default, which the other tests in this file already exercise.
    [Fact]
    public async Task ChangeTimeoutMsSetting_AppliesLiveToTheNextArmedBracket()
    {
        var time = new FakeTimeProvider();
        var (host, pod, mic) = await StartPairedAsync(time);
        await using var owned = host;

        var shorter = TimeSpan.FromMilliseconds(300);
        await host.RunOkAsync($"set-setting --key change-timeout-ms --value {(int)shorter.TotalMilliseconds}");

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.3f));

        // Past the new, shorter setting but still well within the old 1s default — proves the live value is what's used.
        time.Advance(shorter * 1.5);
        Assert.False(await ChangeInProgressAsync(host));
        Sync.AssertVolume(0.3f, await pod.NextStateSyncAsync());
    }
#endif

    /// <summary>docs/service/16-pod-protocol.md §16.6 — the Pod asks when its mirror is stale; the answer is a forced StateSync, never deduplicated.</summary>
    [Fact]
    public async Task ResyncRequest_IsAnswered_EvenWhenNothingHasChangedSinceTheLastSync()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        mic.SimulateExternalChange(volume: 0.8f);
        Sync.AssertVolume(0.8f, await pod.NextStateSyncAsync());

        pod.RequestResync();
        Sync.AssertVolume(0.8f, await pod.NextStateSyncAsync()); // identical to the last one sent, and still sent
    }

    /// <summary>docs/service/16-pod-protocol.md §16.6 "unconditionally": a suspended pair answers too, with the flags-only sync that is the honest state.</summary>
    [Fact]
    public async Task ResyncRequest_IsAnswered_WhileTheAudioIsUnavailable()
    {
        var (host, pod, _) = await StartPairedAsync();
        await using var owned = host;

        host.Audio.RemoveEndpoint("mic");
        Assert.Equal(StateSyncFlags.Paired, (await pod.NextStateSyncAsync()).Flags);

        pod.RequestResync();
        Assert.Equal(StateSyncFlags.Paired, (await pod.NextStateSyncAsync()).Flags);
    }

    /// <summary>A request racing a gesture is answered anyway — the Pod filters it (docs/service/16-pod-protocol.md §16.6); Service withholds nothing.</summary>
    [Fact]
    public async Task ResyncRequest_DuringABracket_IsStillAnswered()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.3f));

        pod.RequestResync();
        Sync.AssertVolume(0.3f, await pod.NextStateSyncAsync());
    }

    [Fact]
    public async Task StrayChangeEnd_IsHarmless()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.EndChange();
        pod.TouchVolume(0.7f);

        await mic.WaitForStateAsync(s => Near(s.Volume, 0.7f));
        Sync.AssertVolume(0.7f, await pod.NextStateSyncAsync()); // no bracket, no resync: the echo is its confirmation
    }

    private static async Task<bool> ChangeInProgressAsync(AurisTestHost host) =>
        ((PairStateInfo)(await host.RunOkAsync("pair-status --serial POD-1")).Data!).IsChangeInProgress;
}
