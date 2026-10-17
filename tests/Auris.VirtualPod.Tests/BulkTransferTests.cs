using System.Buffers.Binary;
using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware.Core1;
using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod.Tests;

/// <summary>
/// The emulated firmware against src/Auris.Pod/src/bulk_transfer.c and tunable_set.c: a TunablesSet received, adopted and
/// echoed; the refusals; the idle timeouts; and what a transfer does to the session around it
/// (docs/root/05-interoperability.md §5.3).
/// </summary>
public class BulkTransferTests
{
    private const StateSyncFlags Live = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable;

    private static byte[] Set(ushort seq, params (TunableKey Key, long Value)[] entries)
    {
        var payload = new List<byte>();
        var entry = new byte[BulkCodec.EntryOverhead + 4];
        foreach (var (key, value) in entries)
        {
            var type = TunableCatalog.All.First(d => d.Key == key).Type;
            payload.AddRange(entry.AsSpan(0, BulkCodec.WriteEntry(entry, (ushort)key, type, value)).ToArray());
        }

        return BulkCodec.Frame(BulkKind.TunablesSet, BulkStatus.Ok, seq, payload.ToArray());
    }

    private sealed record Echo(BulkKind Kind, BulkStatus Status, ushort Seq, Dictionary<TunableKey, long> Values, List<(ushort Key, TunableRejectReason Reason)> Rejected);

    private static Echo ReadEcho(byte[] reply)
    {
        Assert.True(BulkCodec.TryReadHeader(reply, out var header));
        var payload = reply.AsSpan(BulkProtocolInfo.HeaderSize);
        Assert.Equal((int)header.Length, payload.Length);
        Assert.Equal(header.Crc32, BulkCodec.Crc32(payload));

        var values = new Dictionary<TunableKey, long>();
        var rejected = new List<(ushort, TunableRejectReason)>();
        if (payload.Length > 0)
        {
            var count = BinaryPrimitives.ReadUInt16LittleEndian(payload);
            var o = 2;
            for (var i = 0; i < count; i++)
            {
                var key = (TunableKey)BinaryPrimitives.ReadUInt16LittleEndian(payload[o..]);
                var type = (TunableType)payload[o + 2];
                values[key] = BulkCodec.ReadValue(payload[(o + BulkCodec.EntryOverhead)..], type);
                o += BulkCodec.EntryOverhead + TunableCatalog.SizeOf(type);
            }

            var rejectedCount = BinaryPrimitives.ReadUInt16LittleEndian(payload[o..]);
            o += 2;
            for (var i = 0; i < rejectedCount; i++)
            {
                rejected.Add((BinaryPrimitives.ReadUInt16LittleEndian(payload[o..]), (TunableRejectReason)payload[o + 3]));
                o += BulkCodec.RejectionSize;
            }
        }

        return new Echo(header.Kind, header.Status, header.Seq, values, rejected);
    }

    private static long Default(TunableKey key) => TunableCatalog.All.First(d => d.Key == key).Default;

    [Fact]
    public void ASet_IsAdoptedClampedAndEchoed_ThenTheGraceAsksForAStateSync()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();

        pod.ReceiveData(Set(7, (TunableKey.ArcChangeRate, 900), (TunableKey.SlideSettlePxS, 50)));

        var echo = ReadEcho(pod.TakeDataReceived());
        Assert.Equal((BulkKind.TunablesEcho, BulkStatus.Ok, (ushort)7), (echo.Kind, echo.Status, echo.Seq));
        Assert.Equal(TunableCatalog.All.Count, echo.Values.Count);
        Assert.Equal(900, echo.Values[TunableKey.ArcChangeRate]);
        Assert.Equal(300, echo.Values[TunableKey.SlideSettlePxS]); // clamped to its floor
        Assert.Equal(Default(TunableKey.TickMs), echo.Values[TunableKey.TickMs]);
        Assert.Empty(echo.Rejected);

        Assert.Equal(900, pod.Firmware.Core1.Input.ArcChangeRate); // Core 1 took it between ticks
        Assert.False(pod.Mirror.TransferBusy);
        Assert.Empty(pod.TakeSent()); // nothing on the control channel yet

        pod.Advance(Default(TunableKey.ResyncGraceMs));
        Assert.Equal(["ResyncRequest"], pod.TakeSent());

        pod.Receive(new StateSync { Volume = 5000, Flags = Live });
        Assert.Equal(ScreenView.Controls, pod.Screen.View);
    }

    [Fact]
    public void TheLinkGroup_ChangesCore0sTiming()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();

        pod.ReceiveData(Set(1, (TunableKey.ResyncGraceMs, 1500)));
        pod.TakeDataReceived();

        pod.Advance(1000);
        Assert.Empty(pod.TakeSent());
        pod.Advance(500);
        Assert.Equal(["ResyncRequest"], pod.TakeSent());
    }

    [Fact]
    public void AnEmptySet_ReturnsEveryTunableToItsDefault()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.ReceiveData(Set(1, (TunableKey.ArcChangeRate, 900)));
        pod.TakeDataReceived();

        pod.ReceiveData(Set(2));

        var echo = ReadEcho(pod.TakeDataReceived());
        Assert.Equal(BulkStatus.Ok, echo.Status);
        Assert.All(TunableCatalog.All, d => Assert.Equal(d.Default, echo.Values[d.Key]));
        Assert.Equal(Default(TunableKey.ArcChangeRate), pod.Firmware.Core1.Input.ArcChangeRate);
    }

    [Fact]
    public void ADuplicateKey_RejectsTheWholeSet()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.ReceiveData(Set(1, (TunableKey.TickMs, 4)));
        pod.TakeDataReceived();

        pod.ReceiveData(Set(2, (TunableKey.ArcChangeRate, 900), (TunableKey.ArcChangeRate, 1000)));

        var echo = ReadEcho(pod.TakeDataReceived());
        Assert.Equal(BulkStatus.DuplicateKey, echo.Status);
        Assert.Equal(4, echo.Values[TunableKey.TickMs]); // the previous set stands
        Assert.Equal(Default(TunableKey.ArcChangeRate), echo.Values[TunableKey.ArcChangeRate]);
    }

    [Fact]
    public void ABadCrc_ChangesNothing()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        var set = Set(3, (TunableKey.ArcChangeRate, 900));
        set[8] ^= 0xFF;

        pod.ReceiveData(set);

        var echo = ReadEcho(pod.TakeDataReceived());
        Assert.Equal(BulkStatus.BadCrc, echo.Status);
        Assert.Equal(Default(TunableKey.ArcChangeRate), echo.Values[TunableKey.ArcChangeRate]);
    }

    [Fact]
    public void AnUnknownKeyAndAWrongType_AreSkippedAndReported_TheRestAdopted()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        var entries = new byte[16];
        var o = BulkCodec.WriteEntry(entries, 0x7777, TunableType.U16, 5);
        o += BulkCodec.WriteEntry(entries.AsSpan(o), (ushort)TunableKey.TickMs, TunableType.U8, 4);
        o += BulkCodec.WriteEntry(entries.AsSpan(o), (ushort)TunableKey.ArcChangeRate, TunableType.U16, 900);

        pod.ReceiveData(BulkCodec.Frame(BulkKind.TunablesSet, BulkStatus.Ok, 4, entries.AsSpan(0, o)));

        var echo = ReadEcho(pod.TakeDataReceived());
        Assert.Equal(BulkStatus.Ok, echo.Status);
        Assert.Equal(900, echo.Values[TunableKey.ArcChangeRate]);
        Assert.Equal(Default(TunableKey.TickMs), echo.Values[TunableKey.TickMs]);
        Assert.Equal([((ushort)0x7777, TunableRejectReason.UnknownKey), ((ushort)TunableKey.TickMs, TunableRejectReason.WrongType)], echo.Rejected);
    }

    [Fact]
    public void AnUnknownKind_IsRefusedAtTheHeader_WithNoWaitingState()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();

        pod.ReceiveData(BulkCodec.Frame((BulkKind)0x10, BulkStatus.Ok, 9, []));

        var reply = pod.TakeDataReceived();
        Assert.Equal(BulkProtocolInfo.HeaderSize, reply.Length);
        Assert.True(BulkCodec.TryReadHeader(reply, out var header));
        Assert.Equal(((BulkKind)0x90, BulkStatus.Unsupported, (ushort)9), (header.Kind, header.Status, header.Seq));
        Assert.Equal(ScreenView.Controls, pod.Screen.View);

        pod.Advance(2000);
        Assert.Empty(pod.TakeSent()); // nothing owed: no transfer ran
    }

    [Fact]
    public void ASetTooLongToHold_IsDrainedThenRefused()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        var payload = new byte[BulkProtocolInfo.TunablesSetMaxLength + 60];

        pod.ReceiveData(BulkCodec.Frame(BulkKind.TunablesSet, BulkStatus.Ok, 5, payload));

        Assert.Equal(BulkStatus.BadLength, ReadEcho(pod.TakeDataReceived()).Status);
        Assert.Equal(ScreenView.Controls, pod.Screen.View);
    }

    [Fact]
    public void AStreamThatStops_IsDropped_AndThePodAsksAtOnce()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        var set = Set(6, (TunableKey.ArcChangeRate, 900));
        BinaryPrimitives.WriteUInt32LittleEndian(set.AsSpan(4), 40); // the header promises more than comes

        pod.ReceiveData(set);
        Assert.Equal(ScreenView.Configuring, pod.Screen.View);
        Assert.False(pod.Mirror.Controllable);

        pod.Advance(Default(TunableKey.BulkReceiveTimeoutMs));

        Assert.Empty(pod.TakeDataReceived());
        Assert.Equal(["ResyncRequest"], pod.TakeSent());
        Assert.False(pod.Mirror.TransferBusy);
        Assert.Equal(Default(TunableKey.ArcChangeRate), pod.Firmware.TunableSet.Adopted[TunableKey.ArcChangeRate]);
    }

    [Fact]
    public void AReplyTheHostNeverReads_TimesOut_AndThePodAsks()
    {
        var pod = new FirmwareHarness { HostReadingData = false };
        pod.BecomeLive();

        pod.ReceiveData(Set(8, (TunableKey.ArcChangeRate, 900)));
        Assert.True(pod.Mirror.TransferBusy);

        pod.Advance(Default(TunableKey.BulkSendTimeoutMs));

        Assert.Equal(["ResyncRequest"], pod.TakeSent());
        Assert.False(pod.Mirror.TransferBusy);
        Assert.Equal(900, pod.Firmware.TunableSet.Adopted[TunableKey.ArcChangeRate]); // adopted before the reply went out
    }

    [Fact]
    public void AGestureInProgress_IsDropped_WithNoChangeEnd_AndItsRemainsSwallowed()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.PressArc(30);
        Assert.Equal(["ChangeStart", "VolumeChanged Volume=3000"], pod.TakeSent());

        var set = Set(2, (TunableKey.ArcChangeRate, 900));
        BinaryPrimitives.WriteUInt32LittleEndian(set.AsSpan(4), 40); // held open, to look at it
        pod.ReceiveData(set);

        Assert.Equal(ScreenView.Configuring, pod.Screen.View);
        Assert.False(pod.Screen.ArcPressed);
        pod.ReleaseAt(PanelGeometry.ArcPoint(30).X, PanelGeometry.ArcPoint(30).Y);
        Assert.Empty(pod.TakeSent());

        pod.Advance(Default(TunableKey.BulkReceiveTimeoutMs));
        Assert.Equal(["ResyncRequest"], pod.TakeSent());
        pod.Receive(new StateSync { Volume = 5000, Flags = Live });
        Assert.Equal(ScreenView.Controls, pod.Screen.View);
        Assert.Equal(50, pod.Screen.VolumePercent); // the confirmed value, not the dropped gesture's
    }

    [Fact]
    public void TheSettingsPanel_ClosesWhenATransferBegins()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.Touch(233, 150, true);
        for (var y = 175; y <= 400; y += 25)
        {
            pod.NowMs += 10;
            pod.Touch(233, y, true);
        }

        pod.NowMs += 10;
        pod.Touch(233, 400, false);
        Assert.Equal(PanelState.Open, pod.Screen.Panel);

        pod.ReceiveData(Set(3));

        Assert.Equal(PanelState.Hidden, pod.Screen.Panel);
    }

    [Fact]
    public void AHandshakeRequest_EndsATransfer_WithoutAnything()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        var set = Set(4, (TunableKey.ArcChangeRate, 900));
        BinaryPrimitives.WriteUInt32LittleEndian(set.AsSpan(4), 40);
        pod.ReceiveData(set);
        Assert.True(pod.Mirror.TransferBusy);

        pod.Receive(new HandshakeRequest());

        Assert.False(pod.Mirror.TransferBusy);
        Assert.Equal(["Handshake ProtocolVersion=7 FirmwareVersion=0.8.0 BuildType=DevRelease"], pod.TakeSent());
        pod.Advance(2000);
        Assert.Empty(pod.TakeDataReceived());
    }

    [Fact]
    public void BeforeTheFirstStateSync_TheTransferRunsAndTheSessionGoesOn()
    {
        var pod = new FirmwareHarness();
        pod.Receive(new HandshakeRequest());
        pod.TakeSent();

        pod.ReceiveData(Set(1, (TunableKey.TickMs, 3)));

        Assert.Equal(BulkStatus.Ok, ReadEcho(pod.TakeDataReceived()).Status);
        pod.Receive(new StateSync { Volume = 2000, Flags = Live });
        Assert.Equal(ScreenView.Controls, pod.Screen.View);
        Assert.Equal(3, pod.Firmware.Core1.Input.TickMs);
    }

    [Fact]
    public void APacketOutsideASession_IsIgnored()
    {
        var pod = new FirmwareHarness();
        pod.Run();

        pod.ReceiveData(Set(1, (TunableKey.TickMs, 3)));

        Assert.Empty(pod.TakeDataReceived());
        Assert.Equal(Default(TunableKey.TickMs), pod.Firmware.TunableSet.Adopted[TunableKey.TickMs]);
    }
}
