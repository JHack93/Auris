using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.Time.Testing;

namespace Auris.Service.Tests.Flows;

/// <summary>src/Auris.Service/CLAUDE.md §3.6 — echo suppression during Pod-driven gestures.</summary>
public class EchoSuppressionTests
{
    private static readonly TimeSpan GestureTimeout = TimeSpan.FromSeconds(1); // AurisTestHost configuration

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
    public async Task Gesture_ActuatesLive_SuppressesEchoes_ThenResyncsExactlyOnce()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.BeginGesture();
        pod.TouchVolume(0.2f);
        pod.TouchVolume(0.3f);
        pod.TouchVolume(0.4f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.4f)); // every step was actuated live
        pod.EndGesture();

        var resync = await pod.NextStateSyncAsync();
        Sync.AssertVolume(0.4f, resync);

        // Probe: the next sync must be the probe itself, proving no echo sync was queued in between.
        mic.SimulateExternalChange(volume: 0.9f);
        Sync.AssertVolume(0.9f, await pod.NextStateSyncAsync());
        Assert.False(pod.TryTakeStateSync(out _));
    }

    [Fact]
    public async Task ExternalChangeDuringGesture_BecomesVisibleOnlyAtFinalResync()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.BeginGesture();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.3f));
        mic.SimulateExternalChange(muted: true); // accepted tradeoff: suppressed like any echo
        pod.EndGesture();

        var resync = await pod.NextStateSyncAsync();
        Sync.AssertVolume(0.3f, resync);
        Assert.Equal(1, resync.Muted);
    }

    [Fact]
    public async Task LostGestureEnd_EndsOnSlidingTimeoutFromLastPacket()
    {
        var time = new FakeTimeProvider();
        var (host, pod, mic) = await StartPairedAsync(time);
        await using var owned = host;

        pod.BeginGesture();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.3f));

        time.Advance(GestureTimeout * 0.7);
        pod.TouchVolume(0.4f);
        await mic.WaitForStateAsync(s => Near(s.Volume, 0.4f));

        // 1.4× timeout since GestureStart, but only 0.7× since the last packet: still suppressing.
        time.Advance(GestureTimeout * 0.7);
        Assert.True(await GestureActiveAsync(host));

        time.Advance(GestureTimeout * 0.4);
        Assert.False(await GestureActiveAsync(host));

        Sync.AssertVolume(0.4f, await pod.NextStateSyncAsync());
    }

    [Fact]
    public async Task StrayGestureEnd_IsHarmless()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.EndGesture();
        pod.TouchVolume(0.7f);

        await mic.WaitForStateAsync(s => Near(s.Volume, 0.7f));
        Sync.AssertVolume(0.7f, await pod.NextStateSyncAsync());
    }

    private static async Task<bool> GestureActiveAsync(AurisTestHost host) =>
        ((PairStateInfo)(await host.RunOkAsync("pair-status --serial POD-1")).Data!).GestureActive;
}
