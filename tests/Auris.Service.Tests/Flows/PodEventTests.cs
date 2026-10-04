using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Service.Tests.Infrastructure;

namespace Auris.Service.Tests.Flows;

/// <summary>
/// docs/service/22-first-real-pod-run.md §22.2, finding 3: a <c>pod-changed</c> push that repeats the previous one for the same Pod
/// word for word. Harmless to a client (every payload is a full snapshot, docs/service/05-command-surface.md §5), but noise, and it used to happen on every
/// arrival and every departure.
/// </summary>
public class PodEventTests
{
    /// <summary>
    /// Everything pushed for <paramref name="serial"/> since <paramref name="mark"/>, after a sync point: a second Pod's
    /// whole session is processed after anything the first could still produce, so nothing is still on its way.
    /// </summary>
    private static async Task<string[]> PushesForAsync(AurisTestHost host, string serial, int mark, string syncSerial)
    {
        var sync = host.Events.Mark();
        host.Pods.PlugIn(syncSerial);
        await host.Events.WaitForPodStatusAsync(syncSerial, PodStatus.Orphaned, sync);

        return host.Events.All(PipeEventNames.PodChanged, mark)
            .Select(e => e.GetProperty("data"))
            .Where(d => d.GetProperty("serial").GetString() == serial)
            .Select(d => d.GetRawText())
            .ToArray();
    }

    private static void AssertNoRepeats(string[] pushes)
    {
        Assert.NotEmpty(pushes);
        for (var i = 1; i < pushes.Length; i++)
        {
            Assert.False(pushes[i] == pushes[i - 1], $"push {i} repeats push {i - 1}: {pushes[i]}");
        }
    }

    [Fact]
    public async Task Arrival_PushesEachStateOnce()
    {
        await using var host = await AurisTestHost.StartAsync(_ => { });
        var mark = host.Events.Mark();

        host.Pods.PlugIn("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Orphaned, mark);

        var pushes = await PushesForAsync(host, "POD-1", mark, "POD-SYNC");
        AssertNoRepeats(pushes);
        Assert.Equal(["handshaking", "orphaned"], pushes.Select(p => JsonDocument.Parse(p).RootElement.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task Departure_OfAKnownPod_PushesDisconnectedOnce()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"));
        await host.RunOkAsync("set-name --serial POD-1 --name Kept"); // docs/service/06-entity-lifecycle.md §6.1: survives absence, so it is pushed, not removed
        var mark = host.Events.Mark();

        host.Pods.Unplug("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected, mark);

        AssertNoRepeats(await PushesForAsync(host, "POD-1", mark, "POD-SYNC"));
    }

    [Fact]
    public async Task Departure_OfAPairedPod_PushesDisconnectedOnce()
    {
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Paired);
        var mark = host.Events.Mark();

        host.Pods.Unplug("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected, mark);

        AssertNoRepeats(await PushesForAsync(host, "POD-1", mark, "POD-SYNC"));
    }
}
