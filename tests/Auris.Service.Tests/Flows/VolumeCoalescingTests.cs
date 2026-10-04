using Auris.Service.Orchestration;
using Auris.Service.Pairing;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Auris.Service.Tests.Flows;

/// <summary>
/// docs/service/03-macro-architecture.md §3.6, docs/service/04-concurrency.md §4 — a backlog of Pod volume values collapses to the newest instead of being replayed
/// onto the endpoint one by one. The backlog is built by holding the endpoint's writes, as a stalled Core Audio call would.
/// </summary>
public class VolumeCoalescingTests
{
    private static async Task<(AurisTestHost Host, SimulatedPodDevice Pod, SimulatedAudioEndpoint Mic, AurisPair Pair)> StartPairedAsync()
    {
        SimulatedPodDevice pod = null!;
        SimulatedAudioEndpoint mic = null!;
        var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            mic = h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });

        await pod.NextStateSyncAsync();
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        Assert.Equal(Sync.Operational, (await pod.NextStateSyncAsync()).Flags);
        Assert.True(host.Services.GetRequiredService<PairingManager>().TryGet("POD-1", out var pair));
        return (host, pod, mic, pair);
    }

    private static bool Near(float a, float b) => Math.Abs(a - b) < 0.001f;

    /// <summary>The first value is written and stalls; everything the Pod sends meanwhile queues up behind it.</summary>
    private static void AwaitBacklog(AurisPair pair, int messages) =>
        Assert.True(SpinWait.SpinUntil(() => pair.PendingMessages == messages, TimeSpan.FromSeconds(5)),
            $"expected {messages} queued messages, found {pair.PendingMessages}");

    [Fact]
    public async Task VolumeBacklog_IsWrittenOnceAtItsNewestValue_AndTheBracketStillCloses()
    {
        var (host, pod, mic, pair) = await StartPairedAsync();
        await using var owned = host;

        mic.HoldWrites();
        pod.BeginChange();
        pod.TouchVolume(0.10f);
        await mic.WaitForHeldWriteAsync();
        for (var i = 1; i <= 50; i++)
        {
            pod.TouchVolume(0.10f + i * 0.01f);
        }

        pod.EndChange();
        AwaitBacklog(pair, 51);
        mic.ReleaseWrites();

        Sync.AssertVolume(0.60f, await pod.NextStateSyncAsync()); // the bracket's closing resync, with the newest value
        Assert.Collection(mic.Writes,
            first => Assert.True(Near(first.Volume, 0.10f)),
            newest => Assert.True(Near(newest.Volume, 0.60f)));
        Assert.False(pod.TryTakeStateSync(out _));
    }

    [Fact]
    public async Task OnlyConsecutiveVolumeValuesMerge_AMuteKeepsItsPlace()
    {
        var (host, pod, mic, pair) = await StartPairedAsync();
        await using var owned = host;

        mic.HoldWrites();
        pod.BeginChange();
        pod.TouchVolume(0.10f);
        await mic.WaitForHeldWriteAsync();
        pod.TouchVolume(0.20f);
        pod.TouchVolume(0.30f);
        pod.TouchMute(true);
        pod.TouchVolume(0.40f);
        pod.TouchVolume(0.50f);
        pod.EndChange();
        AwaitBacklog(pair, 6);
        mic.ReleaseWrites();

        await pod.NextStateSyncAsync();
        Assert.Collection(mic.Writes,
            w => Assert.True(Near(w.Volume, 0.10f) && !w.Muted),
            w => Assert.True(Near(w.Volume, 0.30f) && !w.Muted),
            w => Assert.True(Near(w.Volume, 0.30f) && w.Muted),
            w => Assert.True(Near(w.Volume, 0.50f) && w.Muted));
    }

    [Fact]
    public async Task WithNoBacklog_EveryValueIsWritten()
    {
        var (host, pod, mic, _) = await StartPairedAsync();
        await using var owned = host;

        pod.BeginChange();
        foreach (var volume in new[] { 0.20f, 0.30f, 0.40f })
        {
            pod.TouchVolume(volume);
            await mic.WaitForStateAsync(s => Near(s.Volume, volume)); // each value lands before the next is sent
        }

        pod.EndChange();
        Sync.AssertVolume(0.40f, await pod.NextStateSyncAsync());
        Assert.Equal([0.20f, 0.30f, 0.40f], mic.Writes.Select(w => MathF.Round(w.Volume, 2)));
    }
}
