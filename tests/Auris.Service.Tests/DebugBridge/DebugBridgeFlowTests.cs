#if AURIS_DEBUG_BRIDGE
using System.IO.Pipes;
using Auris.Contracts.DebugBridge;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Pods;
using Auris.Service.Simulation;
using Auris.Service.Tests.Flows;
using Auris.Service.Tests.Infrastructure;
using Auris.VirtualPod;
using Auris.VirtualPod.Client;

namespace Auris.Service.Tests.DebugBridge;

/// <summary>
/// docs/service/09-debug-bridge.md §9, §9.2, docs/service/10-security.md §10.3 — Auris Service driven by Virtual Pods over the real debug pipe: real preamble,
/// real message-mode framing, real frame encode/decode on both ends. Audio stays simulated.
/// </summary>
public class DebugBridgeFlowTests
{
    private static Task<AurisTestHost> StartAsync(Action<AurisTestHost>? arrange = null, Dictionary<string, string?>? settings = null)
    {
        var all = new Dictionary<string, string?> { ["Auris:DebugBridge:Enabled"] = "true" };
        foreach (var (key, value) in settings ?? [])
        {
            all[key] = value;
        }

        return AurisTestHost.StartAsync(arrange, settings: all);
    }

    [Fact]
    public async Task VirtualPod_IsDiscoveredFromItsPreamble_AndHandshakesManually()
    {
        await using var host = await StartAsync();
        await using var pod = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-1");

        await host.Events.WaitForPodStatusAsync("VPOD-1", PodStatus.Handshaking);
        await pod.NextAsync<HandshakeRequest>(); // nothing is auto-answered: the Pod stays Handshaking until told otherwise
        Assert.Equal(PodStatus.Handshaking, (await host.GetPodAsync("VPOD-1")).Status);

        await pod.SendAsync(new Handshake { ProtocolVersion = ProtocolInfo.Version, FirmwareVersion = new FirmwareVersion(2, 0, 1) });

        await pod.NextAsync<PodName>(); // docs/service/16-pod-protocol.md §16.7: the name comes first
        Assert.Equal(StateSyncFlags.None, (await pod.NextAsync<StateSync>()).Flags);
        await host.Events.WaitForPodStatusAsync("VPOD-1", PodStatus.Orphaned);
        Assert.Equal("2.0.1", (await host.GetPodAsync("VPOD-1")).FirmwareVersion);
    }

    [Fact]
    public async Task FullFlow_PairingExternalChangesAndEchoSuppression_OverTheRealBytePath()
    {
        SimulatedAudioEndpoint mic = null!;
        await using var host = await StartAsync(h => mic = h.Audio.AddEndpoint("mic", "Desk Mic", volume: 0.5f));
        await using var pod = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-1");
        await pod.HandshakeAsync();

        // Pairing: identity first, then the controls.
        await host.RunOkAsync("pair --serial VPOD-1 --endpoint mic");
        Assert.Equal("Desk Mic", AudioAlias.ToString((await pod.NextAsync<AudioName>()).Alias));
        var paired = await pod.NextAsync<StateSync>();
        Assert.Equal(Sync.Operational, paired.Flags);
        Assert.Equal(5000, paired.Volume);

        // A change made elsewhere reaches the Pod.
        mic.SimulateExternalChange(volume: 0.2f);
        Assert.Equal(2000, (await pod.NextAsync<StateSync>()).Volume);

        // A bracketed drag: actuated live, no echo while the finger is down, exactly one authoritative resync after.
        await pod.SendAsync(new ChangeStart());
        await pod.SendAsync(new VolumeChanged { Volume = 3000 });
        await pod.SendAsync(new VolumeChanged { Volume = 4000 });
        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.4f) < 0.001f);
        await pod.SendAsync(new ChangeEnd());
        Assert.Equal(4000, (await pod.NextAsync<StateSync>()).Volume);

        // Probe: the next frame is the probe's own sync, so no echo was queued in between.
        mic.SimulateExternalChange(volume: 0.9f);
        Assert.Equal(9000, (await pod.NextAsync<StateSync>()).Volume);

        // A discrete tap is bracketed the same way.
        await pod.SendAsync(new ChangeStart());
        await pod.SendAsync(new MuteToggled { Muted = 1 });
        await mic.WaitForStateAsync(s => s.Muted);
        await pod.SendAsync(new ChangeEnd());
        Assert.Equal(1, (await pod.NextAsync<StateSync>()).Muted);
    }

    [Fact]
    public async Task MismatchedVendorOrProduct_IsNeverSurfaced_AndItsConnectionIsClosed()
    {
        await using var host = await StartAsync();

        await using var mouse = await VirtualPodConnection.ConnectAsync(host.PipeName, new PodIdentity(0x046D, 0xC077, "NOT-A-POD"));
        await mouse.Disconnected.WaitAsync(TimeSpan.FromSeconds(5));

        await using var pod = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-1");
        await pod.HandshakeAsync();

        var pods = (PodInfo[])(await host.RunOkAsync("list-pods")).Data!;
        Assert.Equal("VPOD-1", Assert.Single(pods).Serial);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            host.Events.WaitForAsync(PipeEventNames.PodChanged, d => d.GetProperty("serial").GetString() == "NOT-A-POD").WaitAsync(TimeSpan.FromMilliseconds(1)));
    }

    [Fact]
    public async Task MalformedPreamble_ClosesTheConnection()
    {
        await using var host = await StartAsync();
        await using var client = new NamedPipeClientStream(".", DebugBridgeProtocol.PipeNameFor(host.PipeName), PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);
        client.ReadMode = PipeTransmissionMode.Message;

        await client.WriteAsync(new byte[] { 0x01, 0x02, 0x03 });

        var read = await client.ReadAsync(new byte[16]).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, read);
        Assert.Empty((PodInfo[])(await host.RunOkAsync("list-pods")).Data!);
    }

    [Fact]
    public async Task HandshakeTimeout_IsTheBridgesOwn_NotTheUsbValue()
    {
        await using var host = await StartAsync(settings: new()
        {
            ["Auris:Pod:HandshakeTimeout"] = "01:00:00",
            ["Auris:DebugBridge:HandshakeTimeout"] = "00:00:00.200",
        });
        await using var pod = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-IDLE");
        await pod.NextAsync<HandshakeRequest>();

        await host.Events.WaitForPodStatusAsync("VPOD-IDLE", PodStatus.Warning);

        var mark = host.Events.Mark();
        await pod.SendAsync(new Handshake { ProtocolVersion = ProtocolInfo.Version }); // late, but still accepted
        await host.Events.WaitForPodStatusAsync("VPOD-IDLE", PodStatus.Orphaned, mark);
    }

    [Fact]
    public async Task ConnectionLoss_IsDetected_ForSeveralIndependentPods()
    {
        await using var host = await StartAsync();
        var kept = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-KEPT");
        var lost = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-LOST");
        await Task.WhenAll(kept.HandshakeAsync(), lost.HandshakeAsync());
        await host.RunOkAsync("set-name --serial VPOD-KEPT --name Kept");

        await lost.DisposeAsync(); // no goodbye message exists: closing the handle is all a crash would do, too
        await host.Events.WaitForPodStatusAsync("VPOD-LOST", PodStatus.Disconnected);
        Assert.Equal(PodStatus.Orphaned, (await host.GetPodAsync("VPOD-KEPT")).Status);

        await kept.DisposeAsync();
        await host.Events.WaitForPodStatusAsync("VPOD-KEPT", PodStatus.Disconnected);
    }

    [Fact]
    public async Task SecondConnectionWithTheSameSerial_IsClosed_AndTheFirstKeepsWorking()
    {
        SimulatedAudioEndpoint mic = null!;
        await using var host = await StartAsync(h => mic = h.Audio.AddEndpoint("mic", "Mic"));
        await using var first = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-1");
        await first.HandshakeAsync();
        await host.RunOkAsync("pair --serial VPOD-1 --endpoint mic");
        await first.NextAsync<AudioName>();
        await first.NextAsync<StateSync>();

        await using var second = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-1");
        await second.Disconnected.WaitAsync(TimeSpan.FromSeconds(5));

        // Let the rejected connection's own departure report land, then prove the first session is still the live one:
        // a later, pipe-level round trip through every mailbox, and a change that must still reach the first Pod.
        for (var i = 0; i < 3; i++)
        {
            await host.RunOkAsync("status");
        }

        mic.SimulateExternalChange(volume: 0.1f);
        Assert.Equal(1000, (await first.NextAsync<StateSync>()).Volume);
        Assert.Equal(PodStatus.Paired, (await host.GetPodAsync("VPOD-1")).Status);
    }

    [Fact]
    public async Task OversizedAndOutOfSequenceMessages_AreSoftErrors()
    {
        await using var host = await StartAsync(h => h.Audio.AddEndpoint("mic", "Mic"));
        await using var pod = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-1");
        await pod.HandshakeAsync();
        await host.RunOkAsync("pair --serial VPOD-1 --endpoint mic");
        await pod.NextAsync<AudioName>();
        await pod.NextAsync<StateSync>();

        await pod.SendAsync(new ChangeEnd()); // stray: a no-op
        await pod.SendAsync(new VolumeChanged { Volume = 7000 }); // unbracketed: still actuated
        Assert.Equal(7000, (await pod.NextAsync<StateSync>()).Volume);

        var oversized = new byte[PodTransport.ReadBufferSize + 40];
        oversized[0] = (byte)ControlMessageId.VolumeChanged;
        await pod.SendRawAsync(oversized);
        await host.Events.WaitForPodStatusAsync("VPOD-1", PodStatus.Warning);
    }

    [Fact]
    public async Task ServiceStopping_ReachesTheVirtualPod_BeforeThePipeCloses()
    {
        var host = await StartAsync();
        await using var pod = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-1");
        await pod.HandshakeAsync();

        await host.StopAsync();

        await pod.NextAsync<ServiceStopping>();
        await pod.Disconnected.WaitAsync(TimeSpan.FromSeconds(5));
        await host.DisposeAsync();
    }

    /// <summary>The emulated firmware (docs/service/09-debug-bridge.md §9.2) answers, pairs and controls on its own.</summary>
    [Fact]
    public async Task EmulatedPod_HandshakesAndControlsItsEndpoint_ThroughItsOwnFirmwareAndTouchPath()
    {
        SimulatedAudioEndpoint mic = null!;
        await using var host = await StartAsync(h => mic = h.Audio.AddEndpoint("mic", "Desk Mic", volume: 0.5f));
        var (device, controller) = StartEmulatedPod(host.PipeName, "VPOD-EMU");
        await using var _ = device;

        await host.Events.WaitForPodStatusAsync("VPOD-EMU", PodStatus.Orphaned);
        Assert.Equal("0.9.0", (await host.GetPodAsync("VPOD-EMU")).FirmwareVersion);
        await RunAsync(controller, "wait view=NoPairing");

        await host.RunOkAsync("pair --serial VPOD-EMU --endpoint mic");
        var screen = await RunAsync(controller, "wait view=Controls volume=50");
        Assert.Equal("Desk Mic", screen["screen"]!["alias"]!.GetValue<string>());
        Assert.Equal("Auris Pod", screen["screen"]!["nameLabel"]!.GetValue<string>());

        await RunAsync(controller, "volume 25");
        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.25f) < 0.001f);
        await RunAsync(controller, "wait mirror.volume=2500 sync=Confirmed");

        await RunAsync(controller, "tap mute");
        await mic.WaitForStateAsync(s => s.Muted);
        await RunAsync(controller, "wait mirror.muted=true sync=Confirmed");
    }

    [Fact]
    public async Task EmulatedPod_ShowsNoService_AfterAGracefulStop()
    {
        var host = await StartAsync();
        var (device, controller) = StartEmulatedPod(host.PipeName, "VPOD-EMU");
        await using var _ = device;
        await host.Events.WaitForPodStatusAsync("VPOD-EMU", PodStatus.Orphaned);

        await host.DisposeAsync();

        await RunAsync(controller, "wait link=WaitingHandshake view=NoService connected=false");
    }

    private static (VirtualPodDevice Device, VirtualPodController Controller) StartEmulatedPod(string commandPipe, string serial)
    {
        var trace = new TraceHub(null);
        var identity = Auris.VirtualPod.Firmware.Board.PodIdentityInfo.Default(serial);
        var device = new VirtualPodDevice(identity, new PodIdentity(PodIdentityPolicy.VendorId, PodIdentityPolicy.ProductId, serial), commandPipe,
            new Auris.VirtualPod.Firmware.Board.RamPodFlash(), trace);
        device.PowerOn();
        return (device, new VirtualPodController(device, trace, null, null));
    }

    private static async Task<System.Text.Json.Nodes.JsonNode> RunAsync(VirtualPodController controller, string command)
    {
        var result = await controller.ExecuteAsync(command);
        Assert.True(result.Ok, $"'{command}': {result.Error}");
        return result.Result!;
    }
}
#endif