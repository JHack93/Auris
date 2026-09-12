using Auris.Contracts.Protocol;

namespace Auris.Service.Tests.Protocol;

public class ControlFrameTests
{
    [Fact]
    public void Encode_ProducesFixedSizeLittleEndianFrame()
    {
        var frame = new byte[ProtocolInfo.FrameSize];

        var written = ControlFrame.Encode(new StateSync { VolumeBasisPoints = 0x1234, Muted = 1, Flags = StateSyncFlags.Paired }, frame);

        Assert.Equal(ProtocolInfo.FrameSize, written);
        Assert.Equal((byte)ControlMessageId.StateSync, frame[0]);
        Assert.Equal(new byte[] { 0x34, 0x12, 0x01, 0x01 }, frame[1..5]);
        Assert.All(frame[5..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void Handshake_RoundTripsSerialAndVersion()
    {
        var frame = new byte[ProtocolInfo.FrameSize];
        ControlFrame.Encode(new Handshake { ProtocolVersion = 7, Serial = SerialNumber.FromString("POD-ABC-123") }, frame);

        Assert.True(ControlFrame.TryReadId(frame, out var id));
        Assert.Equal(ControlMessageId.Handshake, id);
        Assert.True(ControlFrame.TryDecode<Handshake>(frame, out var decoded));
        Assert.Equal(7, decoded.ProtocolVersion);
        Assert.Equal("POD-ABC-123", SerialNumber.ToString(in decoded.Serial));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(ProtocolInfo.FrameSize + 1)]
    public void TryReadId_RejectsWrongLength(int length) =>
        Assert.False(ControlFrame.TryReadId(new byte[length], out _));

    [Fact]
    public void TryReadId_RejectsUnknownId()
    {
        var frame = new byte[ProtocolInfo.FrameSize];
        frame[0] = 0x7F;
        Assert.False(ControlFrame.TryReadId(frame, out _));
    }

    [Fact]
    public void TryDecode_RejectsMismatchedType()
    {
        var frame = new byte[ProtocolInfo.FrameSize];
        ControlFrame.Encode(new GestureStart(), frame);
        Assert.False(ControlFrame.TryDecode<VolumeChanged>(frame, out _));
    }
}
