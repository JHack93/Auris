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
/// docs/service/09-debug-bridge.md §9/§9.1, docs/service/10-security.md §10.3 — Auris Service driven by Virtual Pods over the real debug pipe: real preamble,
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
        var ephemeral = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-EPHEMERAL");
        await Task.WhenAll(kept.HandshakeAsync(), ephemeral.HandshakeAsync());
        await host.RunOkAsync("set-name --serial VPOD-KEPT --name Kept");

        await ephemeral.DisposeAsync(); // no goodbye message exists: closing the handle is all a crash would do, too
        await host.Events.WaitForAsync(PipeEventNames.PodRemoved, d => d.GetProperty("id").GetString() == "VPOD-EPHEMERAL");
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

    [Fact]
    public async Task VirtualPodConsole_DrivesTheService_OneTypedCommandPerFrame()
    {
        SimulatedAudioEndpoint mic = null!;
        await using var host = await StartAsync(h => mic = h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f));
        await using var connection = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-REPL");
        var input = new ScriptedInput();
        var output = new StringWriter();
        var repl = new VirtualPodRepl(connection, input, TextWriter.Synchronized(output)).RunAsync();

        input.Type($"Handshake {ProtocolInfo.Version} 0.9.0");
        await host.Events.WaitForPodStatusAsync("VPOD-REPL", PodStatus.Orphaned);
        await host.RunOkAsync("pair --serial VPOD-REPL --endpoint mic");
        await host.Events.WaitForPodStatusAsync("VPOD-REPL", PodStatus.Paired);

        input.Type("ChangeStart");
        input.Type("VolumeChanged 2500");
        input.Type("ChangeEnd");
        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.25f) < 0.001f);

        input.Type("bogus");
        input.Type("status");
        input.Type("exit");
        await repl.WaitAsync(TimeSpan.FromSeconds(5));

        var log = output.ToString();
        Assert.Contains("<< HandshakeRequest", log);
        Assert.Contains($">> Handshake ProtocolVersion={ProtocolInfo.Version} FirmwareVersion=0.9.0", log);
        Assert.Contains(">> VolumeChanged Volume=2500", log);
        Assert.Contains("!! unknown command 'bogus'", log);
        Assert.Contains("sent 4 frame(s)", log);
        Assert.Equal("0.9.0", (await host.GetPodAsync("VPOD-REPL")).FirmwareVersion);
    }

    [Fact]
    public async Task VirtualPodConsole_Exits_WhenTheServiceGoesAway_EvenWhileBlockedOnInput()
    {
        var host = await StartAsync();
        await using var connection = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-REPL");
        using var input = new BlockingConsoleInput();
        var output = new StringWriter();
        // Started on the pool: if the read ever blocks the caller again, this test fails on its timeout instead of hanging.
        var repl = Task.Run(() => new VirtualPodRepl(connection, input, TextWriter.Synchronized(output)).RunAsync());
        await host.Events.WaitForPodStatusAsync("VPOD-REPL", PodStatus.Handshaking);

        await host.DisposeAsync(); // nobody types anything: the console is parked inside a blocking read

        await repl.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.EndsWith("Disconnected." + Environment.NewLine, output.ToString());
    }

    /// <summary>Behaves like <c>Console.In</c>: its "async" read blocks the calling thread until a line is typed.</summary>
    private sealed class BlockingConsoleInput : TextReader
    {
        private readonly ManualResetEventSlim _never = new();

        public override string? ReadLine()
        {
            _never.Wait();
            return null;
        }

        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) => ValueTask.FromResult(ReadLine());

        protected override void Dispose(bool disposing)
        {
            _never.Set(); // releases the parked read; the event itself is left to the GC so that read never touches a disposed handle
            base.Dispose(disposing);
        }
    }

    /// <summary>Console input typed one line at a time, so the REPL waits for each like it waits for a human.</summary>
    private sealed class ScriptedInput : TextReader
    {
        private readonly System.Threading.Channels.Channel<string> _lines = System.Threading.Channels.Channel.CreateUnbounded<string>();

        public void Type(string line) => _lines.Writer.TryWrite(line);

        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) =>
            await _lines.Reader.ReadAsync(cancellationToken);
    }
}
#endif
