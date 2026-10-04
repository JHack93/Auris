using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Audio;
using Auris.Service.Discovery.CoreAudio;
using Auris.Service.Simulation;
using Auris.Service.Tests.Audio;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Auris.Service.Tests.Flows;

/// <summary>
/// The real audio logic end to end through the full composition: persisted identity across restarts (docs/service/17-audio-endpoint-identity.md §17), live renames
/// (docs/service/03-macro-architecture.md §3.3, docs/service/17-audio-endpoint-identity.md §17.4), endpoint failures (docs/service/03-macro-architecture.md §3.5), event-context plumbing (docs/service/03-macro-architecture.md §3.14), and the Core Audio backend wired in DI (docs/service/09-debug-bridge.md §9).
/// </summary>
public class AudioBackendFlowTests
{
    private const string CamSerial = @"USB\VID_046D&PID_0893\F2A37825";

    private static string NewDataDirectory() => Path.Combine(Path.GetTempPath(), "auris-tests", Guid.NewGuid().ToString("N"));

    private static async Task<AudioInfo> GetAudioAsync(AurisTestHost host, Func<AudioInfo, bool> predicate) =>
        Assert.Single((AudioInfo[])(await host.RunOkAsync("list-audio")).Data!, a => predicate(a));

    /// <summary>Several forced syncs can precede the one a test is after (e.g. a fault and the departure it leads to).</summary>
    private static async Task<StateSync> NextSyncWithFlagsAsync(SimulatedPodDevice pod, StateSyncFlags flags)
    {
        while (true)
        {
            var sync = await pod.NextStateSyncAsync();
            if (sync.Flags == flags)
            {
                return sync;
            }
        }
    }

    private static async Task<(AurisTestHost Host, SimulatedPodDevice Pod, SimulatedAudioEndpoint Mic)> StartPairedAsync()
    {
        SimulatedPodDevice pod = null!;
        SimulatedAudioEndpoint mic = null!;
        var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            mic = h.Audio.AddEndpoint("mic", "Headset Microphone", adapterName: "USB Headset");
        });
        Assert.Equal(StateSyncFlags.None, (await pod.NextStateSyncAsync()).Flags); // orphan first
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await pod.NextAsync<AudioName>();
        Assert.Equal(Sync.Operational, (await pod.NextStateSyncAsync()).Flags);
        return (host, pod, mic);
    }

    [Fact]
    public async Task Restart_WithANewRawEndpointId_ResumesThePairThroughTheHardwareSerial()
    {
        var dataDirectory = NewDataDirectory();
        string audioId;
        await using (var first = await AurisTestHost.StartAsync(h =>
        {
            h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("{0.0.1.00000000}.{old}", "Microfono (Logitech StreamCam)", hardwareInstanceId: CamSerial);
        }, dataDirectory))
        {
            audioId = (await GetAudioAsync(first, _ => true)).Id;
            await first.RunOkAsync($"pair --serial POD-1 --endpoint {audioId}"); // by Service audio ID
        }

        // Driver reinstalled: Windows generated a new endpoint ID, and another device with the same name is present too.
        SimulatedPodDevice pod = null!;
        await using var second = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("{0.0.1.00000000}.{other}", "Microfono (Logitech StreamCam)", hardwareInstanceId: @"USB\VID_046D&PID_0893\OTHERUNIT");
            h.Audio.AddEndpoint("{0.0.1.00000000}.{new}", "Microfono (Logitech StreamCam)", hardwareInstanceId: CamSerial, volume: 0.7f);
        }, dataDirectory);

        var sync = await pod.NextStateSyncAsync();
        Assert.Equal(Sync.Operational, sync.Flags);
        Sync.AssertVolume(0.7f, sync);
        var audio = await GetAudioAsync(second, a => a.Id == audioId);
        Assert.Equal("{0.0.1.00000000}.{new}", audio.EndpointId);
        Assert.Equal(AudioStatus.Active, audio.Status);
        Assert.Equal(audioId, (await second.GetPodAsync("POD-1")).PairedAudioId);
    }

    [Fact]
    public async Task EndpointReportedBeforeBootstrap_IsAnnouncedRemoved_OnceItResolvesToThePersistedEntity()
    {
        var dataDirectory = NewDataDirectory();
        await using (var first = await AurisTestHost.StartAsync(h => h.Audio.AddEndpoint("{raw-1}", "Mic"), dataDirectory))
        {
            await first.RunOkAsync("set-name --endpoint {raw-1} --name Kept");
        }

        await using var second = await AurisTestHost.StartAsync(h => h.Audio.AddEndpoint("{raw-2}", "Mic"), dataDirectory);

        var audio = await GetAudioAsync(second, _ => true);
        Assert.Equal(("Kept", "{raw-2}"), (audio.Name, audio.EndpointId));
        var ephemeral = await second.Events.WaitForAsync(PipeEventNames.AudioChanged, d => d.GetProperty("id").GetString() != audio.Id);
        var ephemeralId = ephemeral.GetProperty("data").GetProperty("id").GetString();
        await second.Events.WaitForAsync(PipeEventNames.AudioRemoved, d => d.GetProperty("id").GetString() == ephemeralId);
    }

    [Fact]
    public async Task WindowsRename_OfThePairedEndpoint_UpdatesListing_AndPushesAudioName()
    {
        var (host, pod, _) = await StartPairedAsync();
        await using var owned = host;

        host.Audio.RenameEndpoint("mic", "Studio Microphone");

        // The Pod shows the endpoint half of the name, not Windows' composed "name (adapter)" form.
        Assert.Equal("Studio Microphone", AudioAlias.ToString((await pod.NextAsync<AudioName>()).Alias));
        var changed = await host.Events.WaitForAsync(PipeEventNames.AudioChanged, d => d.GetProperty("endpointName").GetString() == "Studio Microphone");
        Assert.Equal("Studio Microphone (USB Headset)", changed.GetProperty("data").GetProperty("friendlyName").GetString());
        Assert.Equal("USB Headset", changed.GetProperty("data").GetProperty("adapterName").GetString());
        await host.RunOkAsync("status"); // the hub is serialized: the rename's persistence flush is done before this is served
        Assert.Contains("Studio Microphone", await File.ReadAllTextAsync(Path.Combine(host.DataDirectory, "state.json")));
    }

    [Fact]
    public async Task RenameWhileTheServiceWasStopped_DoesNotLoseThePairing()
    {
        var dataDirectory = NewDataDirectory();
        const string hardware = @"USB\VID_0B05&PID_1B7C\A&2648020B&0&16"; // no serial: recognized by location
        await using (var first = await AurisTestHost.StartAsync(h =>
        {
            h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("{old}", "Altoparlanti", AudioFlow.Render, hardwareInstanceId: hardware, adapterName: "Realtek USB Audio");
        }, dataDirectory))
        {
            await first.RunOkAsync("pair --serial POD-1 --endpoint {old}");
        }

        SimulatedPodDevice pod = null!;
        await using var second = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("{new}", "Desk speakers", AudioFlow.Render, hardwareInstanceId: hardware, adapterName: "Realtek USB Audio");
        }, dataDirectory);

        Assert.Equal("Desk speakers", AudioAlias.ToString((await pod.NextAsync<AudioName>()).Alias));
        await NextSyncWithFlagsAsync(pod, Sync.Operational);
    }

    [Fact]
    public async Task SiblingOutputsOfOneCard_WithIdenticalNames_EachKeepTheirOwnPod_AcrossARestart()
    {
        var dataDirectory = NewDataDirectory();
        const string hardware = @"USB\VID_0B05&PID_1B7C\A&2648020B&0&16";
        var analog = new AudioEndpointSlot(@"\waveout2", 65536);
        var digital = new AudioEndpointSlot(@"\waveout5", 65536);
        void AddOutputs(AurisTestHost h, string analogId, string digitalId, float analogVolume = 0.5f, float digitalVolume = 0.5f)
        {
            h.Audio.AddEndpoint(analogId, "Output", AudioFlow.Render, analogVolume, hardwareInstanceId: hardware, slot: analog, adapterName: "Realtek USB Audio");
            h.Audio.AddEndpoint(digitalId, "Output", AudioFlow.Render, digitalVolume, hardwareInstanceId: hardware, slot: digital, adapterName: "Realtek USB Audio");
        }

        await using (var first = await AurisTestHost.StartAsync(h =>
        {
            h.Pods.PlugIn("POD-ANALOG");
            h.Pods.PlugIn("POD-DIGITAL");
            AddOutputs(h, "{a1}", "{d1}");
        }, dataDirectory))
        {
            await first.RunOkAsync("pair --serial POD-ANALOG --endpoint {a1}");
            await first.RunOkAsync("pair --serial POD-DIGITAL --endpoint {d1}");
        }

        // New raw IDs, reported in the opposite order, with different live volumes to tell them apart.
        SimulatedPodDevice podAnalog = null!, podDigital = null!;
        await using var second = await AurisTestHost.StartAsync(h =>
        {
            podAnalog = h.Pods.PlugIn("POD-ANALOG");
            podDigital = h.Pods.PlugIn("POD-DIGITAL");
            h.Audio.AddEndpoint("{d2}", "Output", AudioFlow.Render, 0.2f, hardwareInstanceId: hardware, slot: digital, adapterName: "Realtek USB Audio");
            h.Audio.AddEndpoint("{a2}", "Output", AudioFlow.Render, 0.8f, hardwareInstanceId: hardware, slot: analog, adapterName: "Realtek USB Audio");
        }, dataDirectory);

        Sync.AssertVolume(0.8f, await NextSyncWithFlagsAsync(podAnalog, Sync.Operational));
        Sync.AssertVolume(0.2f, await NextSyncWithFlagsAsync(podDigital, Sync.Operational));
        Assert.Equal(2, ((AudioInfo[])(await second.RunOkAsync("list-audio")).Data!).Length);
    }

#if AURIS_DEV_TOOLS
    // Gated on the dev surface only for its probe: the assertion needs a StateSync it can order everything else
    // against, and force-resync is the one command that produces one on demand (docs/service/18-release-variants.md §18.1).
    [Fact]
    public async Task WindowsRename_IsNotPushed_WhenASavedNameIsShownInstead()
    {
        var (host, pod, _) = await StartPairedAsync();
        await using var owned = host;
        await host.RunOkAsync("set-name --endpoint mic --name Desk");
        Assert.Equal("Desk", AudioAlias.ToString((await pod.NextAsync<AudioName>()).Alias));
        await pod.NextStateSyncAsync(); // the set-name's own sync
        int AudioNamesSoFar() => pod.ReceivedIds.Count(id => id == ControlMessageId.AudioName);
        var before = AudioNamesSoFar();

        host.Audio.RenameEndpoint("mic", "Studio Microphone");
        await host.Events.WaitForAsync(PipeEventNames.AudioChanged, d => d.GetProperty("endpointName").GetString() == "Studio Microphone");

        // Probe: the rename's forced sync, then the resync's — anything the rename sent arrived before them.
        await host.RunOkAsync("force-resync --serial POD-1");
        await pod.NextStateSyncAsync();
        await pod.NextStateSyncAsync();
        Assert.Equal(before, AudioNamesSoFar());
    }
#endif

    [Fact]
    public async Task EndpointFailingBeforeItsRemovalIsNotified_SuspendsAtOnce_AndDiscoveryConfirmsTheDeparture()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        host.Audio.VanishSilently("mic");
        pod.TouchVolume(0.9f); // the write fails: the endpoint is gone but no notification has arrived

        Assert.Equal(StateSyncFlags.Paired, (await pod.NextStateSyncAsync()).Flags);
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.PairedAudioUnavailable);
        Assert.Equal(AudioStatus.Disconnected, (await GetAudioAsync(host, _ => true)).Status);
        Assert.Equal(0, mic.SubscriberCount);

        host.Audio.AddEndpoint("mic", "Headset Microphone", volume: 0.3f);
        Sync.AssertVolume(0.3f, await NextSyncWithFlagsAsync(pod, Sync.Operational));
    }

    [Fact]
    public async Task EndpointFailingWhileStillPresent_SuspendsThePair_WithoutFakingADeparture()
    {
        var (host, pod, _) = await StartPairedAsync();
        await using var owned = host;

        host.Audio.FailEndpoint("mic");
        var result = await host.RunAsync("set-volume --serial POD-1 --level 20");

        Assert.Equal(CommandStatus.Conflict, result.Status);
        Assert.Equal(StateSyncFlags.Paired, (await pod.NextStateSyncAsync()).Flags);
        Assert.True(host.Audio.UnavailableReports >= 1);
        Assert.True((await GetAudioAsync(host, _ => true)).Present); // discovery still sees it: no departure invented
        var pair = (PairStateInfo)(await host.RunOkAsync("pair-status --serial POD-1")).Data!;
        Assert.Equal(PairChannelState.Suspended, pair.ChannelState);

        // The next availability change retries activation (here: the Pod reconnecting).
        host.Audio.RecoverEndpoint("mic");
        host.Pods.Unplug("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);
        var replugged = host.Pods.PlugIn("POD-1");
        Assert.Equal(Sync.Operational, (await replugged.NextStateSyncAsync()).Flags);
    }

    [Fact]
    public async Task Writes_CarryAFreshEventContext_ThroughToTheEndpoint()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.TouchVolume(0.61f);
        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.61f) < 0.001f);
        var first = mic.LastEventContext;
        await host.RunOkAsync("set-volume --serial POD-1 --level 40");

        Assert.NotEqual(Guid.Empty, first);
        Assert.NotEqual(first, mic.LastEventContext);
        Assert.NotEqual(Guid.Empty, mic.LastEventContext);
    }

    [Fact]
    public async Task UnknownAudioReference_IsNotFound()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"));

        Assert.Equal(CommandStatus.NotFound, (await host.RunAsync($"pair --serial POD-1 --endpoint {Guid.NewGuid()}")).Status);
        Assert.Equal(CommandStatus.NotFound, (await host.RunAsync("pair --serial POD-1 --endpoint {not-present}")).Status);
    }

    [Fact]
    public async Task CoreAudioBackend_InTheFullComposition_DrivesDiscoveryAndControl()
    {
        var system = new FakeCoreAudioSystem();
        system.Add("{0.0.1.00000000}.{mic}", "Microfono (Test)", hardware: CamSerial);
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(
            h => pod = h.Pods.PlugIn("POD-1"),
            settings: new Dictionary<string, string?> { ["Auris:Audio:CoreAudioEnabled"] = "true" },
            services: s => s.AddSingleton<ICoreAudioSystem>(system));

        var audio = await GetAudioAsync(host, _ => true);
        Assert.Equal((CamSerial, AudioFlow.Capture), (audio.HardwareInstanceId, audio.Flow));
        await host.RunOkAsync("pair --serial POD-1 --endpoint {0.0.1.00000000}.{mic}");
        await pod.NextAsync<AudioName>();
        await NextSyncWithFlagsAsync(pod, Sync.Operational);

        await host.RunOkAsync("set-volume --serial POD-1 --level 25");
        Assert.Equal(0.25f, system.Get("{0.0.1.00000000}.{mic}").State.Volume, 3);

        system.Get("{0.0.1.00000000}.{mic}").Active = false;
        system.Handler!.OnDeviceStateChanged("{0.0.1.00000000}.{mic}", active: false);
        await NextSyncWithFlagsAsync(pod, StateSyncFlags.Paired);
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.PairedAudioUnavailable);
    }
}
