using Auris.Contracts.Protocol;
using Auris.PodTestBench.Protocol;

namespace Auris.PodTestBench.Tests;

public class ProtocolTests
{
    [Fact]
    public void Catalog_HoldsEveryMessageOfTheGeneratedCode()
    {
        Assert.Equal(Enum.GetValues<ControlMessageId>().Order(), MessageCatalog.All.Select(m => m.Id).Order());
    }

    [Fact]
    public void Encode_StateSyncFromText_MatchesTheGeneratedEncoder()
    {
        var typed = ControlFrame.Encode(new StateSync { Volume = 3000, Muted = 1, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });

        var text = MessageCatalog.Encode("statesync", new Dictionary<string, string> { ["volume"] = "3000", ["Muted"] = "on", ["Flags"] = "Paired|AudioAvailable" });

        Assert.Equal(typed, text);
    }

    [Fact]
    public void Encode_TextAndVersionFields()
    {
        var bytes = MessageCatalog.Encode("AudioName", new Dictionary<string, string> { ["Flow"] = "Capture", ["Alias"] = "Desk mic" });
        Assert.True(ControlFrame.TryDecode<AudioName>(bytes, out var name));
        Assert.Equal(AudioNameFlow.Capture, name.Flow);
        Assert.Equal("Desk mic", AudioAlias.ToString(in name.Alias));

        var handshake = MessageCatalog.Encode("Handshake", new Dictionary<string, string> { ["ProtocolVersion"] = "4", ["FirmwareVersion"] = "0.8.1", ["BuildType"] = "DevRelease" });
        Assert.Equal(FakeTransport.Handshake().Length, handshake.Length);
        Assert.Equal("0.8.1", MessageCatalog.Decode(handshake).Fields["FirmwareVersion"]!.GetValue<string>());
    }

    [Fact]
    public void Encode_UnknownField_NamesTheFieldsThereAre()
    {
        var error = Assert.Throws<BenchException>(() => MessageCatalog.Encode("SetVolume", new Dictionary<string, string> { ["Level"] = "1" }));
        Assert.Contains("Volume", error.Message);
    }

    [Fact]
    public void Encode_UnknownMessage_ListsTheCatalog()
    {
        var error = Assert.Throws<BenchException>(() => MessageCatalog.Encode("Heartbeat", new Dictionary<string, string>()));
        Assert.Contains("StateSync", error.Message);
    }

    [Fact]
    public void Decode_LegacyHandshake_YieldsTheFieldsItHolds()
    {
        // Protocol 3 and older: no BuildType byte (docs/service/16-pod-protocol.md §16.2).
        var legacy = FakeTransport.Handshake(protocol: 3)[..6];

        var decoded = MessageCatalog.Decode(legacy);

        Assert.False(decoded.WellFormed);
        Assert.Equal(3, decoded.Fields["ProtocolVersion"]!.GetValue<int>());
        Assert.Equal("0.8.0", decoded.Fields["FirmwareVersion"]!.GetValue<string>());
        Assert.False(decoded.Fields.ContainsKey("BuildType"));
    }

    [Fact]
    public void Decode_UnknownId_IsReportedNotDropped()
    {
        var decoded = MessageCatalog.Decode([0x7E, 0x01]);

        Assert.Null(decoded.Id);
        Assert.Equal("Unknown0x7E", decoded.Name);
        Assert.Equal("7E01", decoded.Fields["bytes"]!.GetValue<string>());
    }

    [Fact]
    public void Split_CoalescedTransfer_IntoWholeFrames()
    {
        byte[] transfer = [.. ControlFrame.Encode(new ChangeStart()), .. ControlFrame.Encode(new VolumeChanged { Volume = 4200 }), .. ControlFrame.Encode(new ChangeEnd())];

        var frames = FrameSplitter.Split(transfer);

        Assert.Equal(["ChangeStart", "VolumeChanged", "ChangeEnd"], frames.Select(f => MessageCatalog.Decode(f).Name));
    }

    [Fact]
    public void Split_ShortOrUnknownTail_StaysOneFrame()
    {
        byte[] transfer = [.. ControlFrame.Encode(new ChangeStart()), 0x82, 0x10];

        var frames = FrameSplitter.Split(transfer);

        Assert.Equal(2, frames.Count);
        Assert.Equal([0x82, 0x10], frames[1]);
        Assert.False(MessageCatalog.Decode(frames[1]).WellFormed);
    }
}
