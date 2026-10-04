using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Orchestration;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Auris.Service.Tests.Pods;

/// <summary>docs/service/06-entity-lifecycle.md §6.1–§6.3, docs/service/08-shutdown.md §8, docs/service/16-pod-protocol.md §16.5 — how Pods come and go.</summary>
public class PodLifecycleTests
{
    [Fact]
    public async Task Shutdown_SendsServiceStopping_AsTheLastFrame_ToCompatiblePodsOnly()
    {
        SimulatedPodDevice paired = null!, orphan = null!, old = null!;
        var host = await AurisTestHost.StartAsync(h =>
        {
            paired = h.Pods.PlugIn("PAIRED");
            orphan = h.Pods.PlugIn("ORPHAN");
            old = h.Pods.PlugIn("OLD", protocolVersion: 99);
            h.Audio.AddEndpoint("mic", "Mic");
        });
        await host.RunOkAsync("pair --serial PAIRED --endpoint mic");
        Assert.Equal(Flows.Sync.Operational, (await NextNonOrphanSyncAsync(paired)).Flags);
        await orphan.NextStateSyncAsync();
        await old.NextAsync<HandshakeRejected>();

        await host.StopAsync();

        await paired.NextAsync<ServiceStopping>();
        await orphan.NextAsync<ServiceStopping>();
        await Task.WhenAll(paired.Closed, orphan.Closed, old.Closed).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ControlMessageId.ServiceStopping, paired.ReceivedIds[^1]);
        Assert.Equal(ControlMessageId.ServiceStopping, orphan.ReceivedIds[^1]);
        Assert.DoesNotContain(ControlMessageId.ServiceStopping, old.ReceivedIds);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task TransportClosingOnItsOwn_DisconnectsThePod_EvenWithoutADepartureReport()
    {
        SimulatedPodDevice pod = null!;
        SimulatedAudioEndpoint mic = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            mic = h.Audio.AddEndpoint("mic", "Mic");
        });
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Paired);

        pod.Disconnect(); // the byte stream ends; the discovery source says nothing

        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);
        await host.Events.WaitForAsync(PipeEventNames.AudioChanged, d => d.GetProperty("status").GetString() == "idle");

        // Awaited, not asserted: the Orchestrator announces "idle" while the pair unsubscribes on its own loop, and
        // nothing orders the two — the unsubscribe is certain, not necessarily finished by the time the event lands.
        await mic.WaitForSubscriberCountAsync(0);
    }

    [Fact]
    public async Task DuplicateSerial_FromAnotherTransport_NeverDisturbsTheAttachedPod()
    {
        SimulatedPodDevice original = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            original = h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic");
        });
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Orphaned);

        // A second source reporting the same serial (e.g. a Virtual Pod impersonating a real one), then losing it.
        var impostor = new SimulatedPodDevice("POD-1", TimeSpan.FromSeconds(3));
        var inbox = host.Services.GetRequiredService<IOrchestratorInbox>();
        inbox.Post(new PodArrived("POD-1", impostor.HostTransport));
        await impostor.Closed.WaitAsync(TimeSpan.FromSeconds(5)); // rejected: its transport is closed, never attached
        inbox.Post(new PodDeparted("POD-1", impostor.HostTransport));

        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        Assert.Equal(Flows.Sync.Operational, (await NextNonOrphanSyncAsync(original)).Flags);
        Assert.True((await host.GetPodAsync("POD-1")).Connected);
        Assert.Empty(impostor.ReceivedIds);
    }

    [Fact]
    public async Task PairedAudio_IsActiveOnlyWhileItsPodIsLive()
    {
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic");
            h.Audio.AddEndpoint("spk", "Speakers", AudioFlow.Render);
        });
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await host.RunOkAsync("set-name --serial POD-1 --name Kept");

        var audios = (AudioInfo[])(await host.RunOkAsync("list-audio")).Data!;
        Assert.Equal(AudioStatus.Active, Assert.Single(audios, a => a.EndpointId == "mic").Status);
        Assert.Equal(AudioStatus.Idle, Assert.Single(audios, a => a.EndpointId == "spk").Status);

        host.Pods.Unplug("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);
        audios = (AudioInfo[])(await host.RunOkAsync("list-audio")).Data!;
        Assert.Equal(AudioStatus.Idle, Assert.Single(audios, a => a.EndpointId == "mic").Status);
    }

    private static async Task<StateSync> NextNonOrphanSyncAsync(SimulatedPodDevice pod)
    {
        while (true)
        {
            var sync = await pod.NextStateSyncAsync();
            if (sync.Flags != StateSyncFlags.None)
            {
                return sync;
            }
        }
    }
}
