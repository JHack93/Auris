using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.Time.Testing;

namespace Auris.Service.Tests.Flows;

/// <summary>src/Auris.Service/CLAUDE.md §3.6 — echo suppression during Pod-driven changes.</summary>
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
    public async Task ExternalChangeDuringBracket_BecomesVisibleOnlyAtFinalResync()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.3f));
        mic.SimulateExternalChange(muted: true); // accepted tradeoff: suppressed like any echo
        pod.EndChange();

        var resync = await pod.NextStateSyncAsync();
        Sync.AssertVolume(0.3f, resync);
        Assert.Equal(1, resync.Muted);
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

    [Fact]
    public async Task StrayChangeEnd_IsHarmless()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.EndChange();
        pod.TouchVolume(0.7f);

        await mic.WaitForStateAsync(s => Near(s.Volume, 0.7f));
        Sync.AssertVolume(0.7f, await pod.NextStateSyncAsync());
    }

    private static async Task<bool> ChangeInProgressAsync(AurisTestHost host) =>
        ((PairStateInfo)(await host.RunOkAsync("pair-status --serial POD-1")).Data!).IsChangeInProgress;
}
