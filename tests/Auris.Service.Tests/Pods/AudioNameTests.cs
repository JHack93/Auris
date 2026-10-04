using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Simulation;
using Auris.Service.Tests.Flows;
using Auris.Service.Tests.Infrastructure;

namespace Auris.Service.Tests.Pods;

/// <summary>docs/service/16-pod-protocol.md §16.4 — when the Pod is told what it is driving.</summary>
public class AudioNameTests
{
    private static async Task<(AurisTestHost Host, SimulatedPodDevice Pod)> StartOrphanAsync(Action<AurisTestHost>? arrange = null)
    {
        SimulatedPodDevice pod = null!;
        var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Headset Microphone");
            h.Audio.AddEndpoint("spk", "Speakers", AudioFlow.Render);
            arrange?.Invoke(h);
        });

        Assert.Equal(StateSyncFlags.None, (await pod.NextStateSyncAsync()).Flags);
        return (host, pod);
    }

    [Fact]
    public async Task Pairing_SendsAudioName_BeforeTheStateSyncThatShowsTheControls()
    {
        var (host, pod) = await StartOrphanAsync();
        await using var owned = host;

        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");

        var name = await pod.NextAsync<AudioName>();
        Assert.Equal(AudioNameFlow.Capture, name.Flow);
        Assert.Equal("Headset Microphone", AudioAlias.ToString(in name.Alias)); // no saved name: the Windows name
        Assert.Equal(Sync.Operational, (await pod.NextStateSyncAsync()).Flags);

        var ids = pod.ReceivedIds;
        Assert.True(ids.ToList().LastIndexOf(ControlMessageId.AudioName) < ids.ToList().LastIndexOf(ControlMessageId.StateSync));
    }

    [Fact]
    public async Task SavedName_IsUsed_AndARenameWhilePairedIsPushed()
    {
        var (host, pod) = await StartOrphanAsync();
        await using var owned = host;
        await host.RunOkAsync("set-name --endpoint spk --name \"Desk Speakers\"");

        await host.RunOkAsync("pair --serial POD-1 --endpoint spk");
        var first = await pod.NextAsync<AudioName>();
        Assert.Equal(AudioNameFlow.Render, first.Flow);
        Assert.Equal("Desk Speakers", AudioAlias.ToString(in first.Alias));

        await host.RunOkAsync("set-name --endpoint spk --name Monitors");
        Assert.Equal("Monitors", AudioAlias.ToString((await pod.NextAsync<AudioName>()).Alias));

        await host.RunOkAsync("set-name --endpoint spk --name \"\""); // cleared: back to the Windows name
        Assert.Equal("Speakers", AudioAlias.ToString((await pod.NextAsync<AudioName>()).Alias));
    }

    [Fact]
    public async Task RepairingToAnotherCard_SendsTheNewIdentity()
    {
        var (host, pod) = await StartOrphanAsync();
        await using var owned = host;

        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await pod.NextAsync<AudioName>();
        await host.RunOkAsync("pair --serial POD-1 --endpoint spk");

        var name = await pod.NextAsync<AudioName>();
        Assert.Equal("Speakers", AudioAlias.ToString(in name.Alias));
        Assert.Equal(AudioNameFlow.Render, name.Flow);
    }

    [Fact]
    public async Task AudioReturning_ResendsAudioName_ButItsLossDoesNot()
    {
        var (host, pod) = await StartOrphanAsync();
        await using var owned = host;
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await pod.NextAsync<AudioName>();
        Assert.Equal(Sync.Operational, (await pod.NextStateSyncAsync()).Flags);

        host.Audio.RemoveEndpoint("mic");
        Assert.Equal(StateSyncFlags.Paired, (await pod.NextStateSyncAsync()).Flags);
        Assert.False(pod.TryTake<AudioName>(out _)); // everything queued before that StateSync has arrived

        host.Audio.AddEndpoint("mic", "Headset Microphone");
        Assert.Equal("Headset Microphone", AudioAlias.ToString((await pod.NextAsync<AudioName>()).Alias));
    }

    [Fact]
    public async Task PodReconnectingWhilePaired_GetsAudioNameAgain()
    {
        var (host, pod) = await StartOrphanAsync();
        await using var owned = host;
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await pod.NextAsync<AudioName>();

        host.Pods.Unplug("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);
        var replugged = host.Pods.PlugIn("POD-1");

        Assert.Equal("Headset Microphone", AudioAlias.ToString((await replugged.NextAsync<AudioName>()).Alias));
    }

    [Fact]
    public async Task UnpairedPod_IsNeverSentAudioName()
    {
        var (host, pod) = await StartOrphanAsync();
        await using var owned = host;
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await pod.NextAsync<AudioName>();

        await host.RunOkAsync("unpair --serial POD-1");
        await host.RunOkAsync("set-name --endpoint mic --name Renamed"); // the old card, no longer paired

        // Probe: pairing elsewhere produces an AudioName; it must be the first one since the unpair.
        await host.RunOkAsync("pair --serial POD-1 --endpoint spk");
        Assert.Equal("Speakers", AudioAlias.ToString((await pod.NextAsync<AudioName>()).Alias));
    }
}
