using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Simulation;
using Auris.Service.Tests.Flows;
using Auris.Service.Tests.Infrastructure;

namespace Auris.Service.Tests.Pods;

/// <summary>docs/service/16-pod-protocol.md §16.7 — when the Pod is told its own name.</summary>
public class PodNameTests
{
    private static string NameOf(in PodName message) => PodNameText.ToString(in message.Name);

    private static int IndexOf(IReadOnlyList<ControlMessageId> ids, ControlMessageId id) => ids.ToList().IndexOf(id);

    [Fact]
    public async Task OrphanPod_IsSentAnEmptyName_BeforeItsStateSync()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-1"));

        Assert.Equal(StateSyncFlags.None, (await pod.NextStateSyncAsync()).Flags);
        Assert.Equal("", NameOf(await pod.NextAsync<PodName>()));

        var ids = pod.ReceivedIds;
        Assert.True(IndexOf(ids, ControlMessageId.PodName) < IndexOf(ids, ControlMessageId.StateSync));
    }

    [Fact]
    public async Task PairedPodGoingLive_GetsPodName_ThenAudioName_ThenStateSync()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Audio.AddEndpoint("mic", "Mic"));
        var first = host.Pods.PlugIn("POD-1");
        await first.NextStateSyncAsync();
        await host.RunOkAsync("set-name --serial POD-1 --name \"Desk Pod\"");
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await first.NextAsync<AudioName>();

        host.Pods.Unplug("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);
        var pod = host.Pods.PlugIn("POD-1");

        Assert.Equal("Desk Pod", NameOf(await pod.NextAsync<PodName>()));
        await pod.NextAsync<AudioName>();
        Assert.Equal(Sync.Operational, (await pod.NextStateSyncAsync()).Flags);

        var ids = pod.ReceivedIds;
        Assert.True(IndexOf(ids, ControlMessageId.PodName) < IndexOf(ids, ControlMessageId.AudioName));
        Assert.True(IndexOf(ids, ControlMessageId.AudioName) < IndexOf(ids, ControlMessageId.StateSync));
    }

    [Fact]
    public async Task Rename_IsPushedToALivePod_AndClearingItSendsEmpty()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-1"));
        await pod.NextAsync<PodName>();

        await host.RunOkAsync("set-name --serial POD-1 --name Studio");
        Assert.Equal("Studio", NameOf(await pod.NextAsync<PodName>()));

        await host.RunOkAsync("set-name --serial POD-1 --name \"\"");
        Assert.Equal("", NameOf(await pod.NextAsync<PodName>()));
    }

    [Fact]
    public async Task Forget_SendsAnEmptyName()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-1"));
        await pod.NextAsync<PodName>();
        await host.RunOkAsync("set-name --serial POD-1 --name Studio");
        await pod.NextAsync<PodName>();

        await host.RunOkAsync("forget --serial POD-1");
        Assert.Equal("", NameOf(await pod.NextAsync<PodName>()));
    }

    [Fact]
    public async Task LongName_IsCutOnACharacterBoundary()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-1"));
        await pod.NextAsync<PodName>();

        // 23 ASCII bytes, then a 2-byte character that would end one byte past the 24-byte field.
        await host.RunOkAsync("set-name --serial POD-1 --name \"Microfono della scrivanè\"");
        Assert.Equal("Microfono della scrivan", NameOf(await pod.NextAsync<PodName>()));
    }
}
