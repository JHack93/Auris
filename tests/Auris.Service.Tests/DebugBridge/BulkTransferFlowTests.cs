#if AURIS_DEBUG_BRIDGE && AURIS_DEV_TOOLS
using System.Buffers.Binary;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;
using Auris.VirtualPod.Client;

namespace Auris.Service.Tests.DebugBridge;

/// <summary>
/// docs/root/05-interoperability.md §5.3 — a Dev-Release Service's tunables transfer over the debug bridge's two pipes, with the test playing the
/// Pod's side by hand: the set right after the handshake and before anything else, the session held until the echo,
/// every way out ending in a re-introduction, and the echo reported as what the Pod runs on.
/// </summary>
public class BulkTransferFlowTests
{
    private static Task<AurisTestHost> StartAsync(Action<AurisTestHost>? arrange = null) =>
        AurisTestHost.StartAsync(arrange, settings: new Dictionary<string, string?> { ["Auris:DebugBridge:Enabled"] = "true" });

    private static Task<VirtualPodConnection> ConnectAsync(AurisTestHost host, string serial = "VPOD-1") =>
        VirtualPodConnection.ConnectAsync(
            host.PipeName, new PodIdentity(PodIdentityPolicy.VendorId, PodIdentityPolicy.ProductId, serial), withDataChannel: true);

    private sealed record ReceivedSet(ushort Seq, Dictionary<TunableKey, long> Overrides);

    /// <summary>Reads one TunablesSet off the data pipe, as the Pod reassembles it.</summary>
    private static async Task<ReceivedSet> ReadSetAsync(VirtualPodConnection pod)
    {
        var first = await pod.DataPackets.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(BulkCodec.TryReadHeader(first, out var header));
        Assert.Equal(BulkKind.TunablesSet, header.Kind);
        var payload = new List<byte>(first[BulkProtocolInfo.HeaderSize..]);
        while (payload.Count < header.Length)
        {
            payload.AddRange(await pod.DataPackets.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        }

        var bytes = payload.ToArray();
        Assert.Equal(header.Crc32, BulkCodec.Crc32(bytes));
        var overrides = new Dictionary<TunableKey, long>();
        for (var o = 0; o < bytes.Length;)
        {
            var type = (TunableType)bytes[o + 2];
            overrides[(TunableKey)BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(o))] = BulkCodec.ReadValue(bytes.AsSpan(o + 3), type);
            o += BulkCodec.EntryOverhead + TunableCatalog.SizeOf(type);
        }

        return new ReceivedSet(header.Seq, overrides);
    }

    /// <summary>The Pod's echo: every tunable, the set's overrides adopted (clamped), in 64-byte packets.</summary>
    private static async Task EchoAsync(VirtualPodConnection pod, ReceivedSet set, BulkStatus status = BulkStatus.Ok)
    {
        var table = new List<byte>();
        table.AddRange(BitConverter.GetBytes((ushort)TunableCatalog.All.Count));
        var entry = new byte[BulkCodec.EntryOverhead + 4];
        foreach (var d in TunableCatalog.All)
        {
            var value = status == BulkStatus.Ok && set.Overrides.TryGetValue(d.Key, out var v) ? Math.Clamp(v, d.Min, d.Max) : d.Default;
            table.AddRange(entry.AsSpan(0, BulkCodec.WriteEntry(entry, (ushort)d.Key, d.Type, value)).ToArray());
        }

        table.AddRange(BitConverter.GetBytes((ushort)0));
        var reply = BulkCodec.Frame(BulkKind.TunablesEcho, status, set.Seq, table.ToArray());
        for (var o = 0; o < reply.Length; o += BulkProtocolInfo.PacketSize)
        {
            await pod.SendDataAsync(reply.AsMemory(o, Math.Min(BulkProtocolInfo.PacketSize, reply.Length - o)));
        }
    }

    private static async Task<IReadOnlyList<PodTunableInfo>> TunablesAsync(AurisTestHost host, string serial = "VPOD-1") =>
        (IReadOnlyList<PodTunableInfo>)(await host.RunOkAsync($"get-pod-tunable --serial {serial}")).Data!;

    [Fact]
    public async Task TheSet_GoesRightAfterTheHandshake_AndTheIntroductionWaitsForTheEcho()
    {
        await using var host = await StartAsync();
        await using var pod = await ConnectAsync(host);
        await pod.NextAsync<HandshakeRequest>();
        await pod.SendAsync(new Handshake { ProtocolVersion = ProtocolInfo.Version });

        var set = await ReadSetAsync(pod);
        Assert.Empty(set.Overrides); // nothing saved: an empty set, which means "all defaults"
        Assert.Equal(PodStatus.Handshaking, (await host.GetPodAsync("VPOD-1")).Status);
        Assert.False(pod.Frames.TryRead(out _)); // nothing on the control channel while the transfer holds the session

        await EchoAsync(pod, set);

        await pod.NextAsync<PodName>();
        Assert.Equal(StateSyncFlags.None, (await pod.NextAsync<StateSync>()).Flags);
        var tunables = await TunablesAsync(host);
        Assert.All(tunables, t => Assert.True(t.Delivered));
        Assert.Equal("3600", Assert.Single(tunables, t => t.Key == "arc-change-rate").Adopted);
    }

    [Fact]
    public async Task ASave_SendsTheWholeSet_HoldsTheSession_AndReportsWhatThePodAdopted()
    {
        SimulatedAudioEndpoint mic = null!;
        await using var host = await StartAsync(h => mic = h.Audio.AddEndpoint("mic", "Desk Mic", volume: 0.5f));
        await using var pod = await ConnectAsync(host);
        await pod.NextAsync<HandshakeRequest>();
        await pod.SendAsync(new Handshake { ProtocolVersion = ProtocolInfo.Version });
        await EchoAsync(pod, await ReadSetAsync(pod));
        await pod.NextAsync<PodName>();
        await pod.NextAsync<StateSync>();
        await host.RunOkAsync("pair --serial VPOD-1 --endpoint mic");
        await pod.NextAsync<AudioName>();
        await pod.NextAsync<StateSync>();

        await host.RunOkAsync("set-pod-tunable --serial VPOD-1 --key arc-change-rate --value 900");
        var first = await ReadSetAsync(pod);
        Assert.Equal(900, Assert.Single(first.Overrides).Value);
        await EchoAsync(pod, first);
        await pod.NextAsync<PodName>(); // the session went live again: re-introduced, ending in a StateSync
        await pod.NextAsync<AudioName>();
        await pod.NextAsync<StateSync>();

        // A second save carries both overrides — the whole set, never a delta — and a gesture sent meanwhile is ignored.
        var saved = await host.RunOkAsync("set-pod-tunable --serial VPOD-1 --key slide-settle-px-s --value 300");
        Assert.Contains("Sent", saved.Message);
        var second = await ReadSetAsync(pod);
        Assert.Equal(2, second.Overrides.Count);
        await pod.SendAsync(new ChangeStart());
        await pod.SendAsync(new VolumeChanged { Volume = 9000 });
        await EchoAsync(pod, second);
        await pod.NextAsync<PodName>();
        await pod.NextAsync<AudioName>();
        Assert.Equal(5000, (await pod.NextAsync<StateSync>()).Volume);
        Assert.Equal(0.5f, mic.State.Volume);

        var tunables = await TunablesAsync(host);
        Assert.Equal(("900", "900"), Assert.Single(tunables, t => t.Key == "arc-change-rate") is var a ? (a.Value, a.Adopted) : default);
        Assert.All(tunables, t => Assert.True(t.Delivered));
    }

    [Fact]
    public async Task NoEcho_TimesOut_AndTheSessionGoesOnRegardless()
    {
        await using var host = await StartAsync();
        await host.RunOkAsync("set-setting --key pod-bulk-reply-timeout-ms --value 200");
        await using var pod = await ConnectAsync(host);
        await pod.NextAsync<HandshakeRequest>();
        await pod.SendAsync(new Handshake { ProtocolVersion = ProtocolInfo.Version });
        await ReadSetAsync(pod);

        // Never answered: the transfer fails, and Service still closes it with the introduction and its StateSync.
        await pod.NextAsync<PodName>();
        await pod.NextAsync<StateSync>();
        var tunables = await TunablesAsync(host);
        Assert.All(tunables, t => Assert.False(t.Delivered));
        Assert.All(tunables, t => Assert.Null(t.Adopted));
        Assert.Contains("no reply", tunables[0].Detail);
    }

    [Fact]
    public async Task ALeftoverPacket_IsSkipped_AndTheRealEchoStillCounts()
    {
        await using var host = await StartAsync();
        await using var pod = await ConnectAsync(host);
        await pod.NextAsync<HandshakeRequest>();
        await pod.SendAsync(new Handshake { ProtocolVersion = ProtocolInfo.Version });
        var set = await ReadSetAsync(pod);

        await pod.SendDataAsync(new byte[] { 0x81, 0x00, 0x99, 0x99, 0x00, 0x00, 0x00, 0x00 }); // not this set's echo
        await EchoAsync(pod, set);

        await pod.NextAsync<PodName>();
        await pod.NextAsync<StateSync>();
        Assert.All(await TunablesAsync(host), t => Assert.True(t.Delivered));
    }

    [Fact]
    public async Task ARefusedSet_IsReported_AndThePodsTableShown()
    {
        await using var host = await StartAsync();
        await using var pod = await ConnectAsync(host);
        await pod.NextAsync<HandshakeRequest>();
        await pod.SendAsync(new Handshake { ProtocolVersion = ProtocolInfo.Version });

        await EchoAsync(pod, await ReadSetAsync(pod), BulkStatus.BadCrc);

        await pod.NextAsync<PodName>();
        await pod.NextAsync<StateSync>();
        var tunables = await TunablesAsync(host);
        Assert.All(tunables, t => Assert.False(t.Delivered));
        Assert.Equal("2000", Assert.Single(tunables, t => t.Key == "resync-timeout-ms").Adopted);
        Assert.Contains("BadCrc", tunables[0].Detail);
    }

    [Fact]
    public async Task APodWithoutADataPipe_IsIntroducedAtOnce_WithNoTransfer()
    {
        await using var host = await StartAsync();
        await using var pod = await VirtualPodConnection.ConnectAsync(host.PipeName, "VPOD-1");

        await pod.HandshakeAsync(); // PodName and StateSync straight after the Handshake

        Assert.Contains("next connects", (await host.RunOkAsync("set-pod-tunable --serial VPOD-1 --key tick-ms --value 3")).Message);
    }
}
#endif
