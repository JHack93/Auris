using System.Runtime.CompilerServices;
using Auris.Contracts.Protocol;

namespace Auris.Service.Tests.Protocol;

/// <summary>docs/service/16-pod-protocol.md §16.1/§16.2 — the v1 wire format.</summary>
public class ControlFrameTests
{
    public static TheoryData<ControlMessageId, int> FrameSizes => new()
    {
        { ControlMessageId.HandshakeRequest, 1 },
        { ControlMessageId.StateSync, 5 },
        { ControlMessageId.SetVolume, 3 },
        { ControlMessageId.SetMute, 2 },
        { ControlMessageId.HandshakeRejected, 3 },
        { ControlMessageId.AudioName, 26 },
        { ControlMessageId.ServiceStopping, 1 },
        { ControlMessageId.PodName, 25 },
        { ControlMessageId.Handshake, 7 },
        { ControlMessageId.VolumeChanged, 3 },
        { ControlMessageId.MuteToggled, 2 },
        { ControlMessageId.ChangeStart, 1 },
        { ControlMessageId.ChangeEnd, 1 },
    };

    [Theory]
    [MemberData(nameof(FrameSizes))]
    public void EveryMessage_EncodesToItsCatalogSize_NeverPadded(ControlMessageId id, int expectedBytes)
    {
        var frame = id switch
        {
            ControlMessageId.HandshakeRequest => ControlFrame.Encode(new HandshakeRequest()),
            ControlMessageId.StateSync => ControlFrame.Encode(new StateSync()),
            ControlMessageId.SetVolume => ControlFrame.Encode(new SetVolume()),
            ControlMessageId.SetMute => ControlFrame.Encode(new SetMute()),
            ControlMessageId.HandshakeRejected => ControlFrame.Encode(new HandshakeRejected()),
            ControlMessageId.AudioName => ControlFrame.Encode(new AudioName()),
            ControlMessageId.ServiceStopping => ControlFrame.Encode(new ServiceStopping()),
            ControlMessageId.PodName => ControlFrame.Encode(new PodName()),
            ControlMessageId.Handshake => ControlFrame.Encode(new Handshake()),
            ControlMessageId.VolumeChanged => ControlFrame.Encode(new VolumeChanged()),
            ControlMessageId.MuteToggled => ControlFrame.Encode(new MuteToggled()),
            ControlMessageId.ChangeStart => ControlFrame.Encode(new ChangeStart()),
            ControlMessageId.ChangeEnd => ControlFrame.Encode(new ChangeEnd()),
            _ => throw new ArgumentOutOfRangeException(nameof(id)),
        };

        Assert.Equal(expectedBytes, frame.Length);
        Assert.Equal((byte)id, frame[0]);
    }

    [Fact]
    public void DeclaredPayloadSizes_MatchTheStructLayouts()
    {
        // Empty messages are the exception: an empty C# struct still occupies 1 byte, which is why PayloadSize is explicit.
        Assert.Equal(StateSync.PayloadSize, Unsafe.SizeOf<StateSync>());
        Assert.Equal(SetVolume.PayloadSize, Unsafe.SizeOf<SetVolume>());
        Assert.Equal(SetMute.PayloadSize, Unsafe.SizeOf<SetMute>());
        Assert.Equal(HandshakeRejected.PayloadSize, Unsafe.SizeOf<HandshakeRejected>());
        Assert.Equal(AudioName.PayloadSize, Unsafe.SizeOf<AudioName>());
        Assert.Equal(PodName.PayloadSize, Unsafe.SizeOf<PodName>());
        Assert.Equal(Handshake.PayloadSize, Unsafe.SizeOf<Handshake>());
        Assert.Equal(VolumeChanged.PayloadSize, Unsafe.SizeOf<VolumeChanged>());
        Assert.Equal(MuteToggled.PayloadSize, Unsafe.SizeOf<MuteToggled>());
    }

    [Fact]
    public void MessageIds_AreSplitByDirection()
    {
        foreach (var id in Enum.GetValues<ControlMessageId>())
        {
            var podToService = id is ControlMessageId.Handshake or ControlMessageId.VolumeChanged or ControlMessageId.MuteToggled
                or ControlMessageId.ChangeStart or ControlMessageId.ChangeEnd or ControlMessageId.ResyncRequest or ControlMessageId.EnterLoaderAck or ControlMessageId.ReconnectRequest;
            Assert.Equal(podToService, (byte)id >= 0x81);
        }
    }

    [Fact]
    public void StateSync_IsLittleEndian_InFieldOrder()
    {
        var frame = ControlFrame.Encode(new StateSync { Volume = 0x1234, Muted = 1, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });

        Assert.Equal(new byte[] { 0x02, 0x34, 0x12, 0x01, 0x03 }, frame);
    }

    [Fact]
    public void Handshake_CarriesProtocolThenFirmwareVersionThenBuildType()
    {
        var frame = ControlFrame.Encode(new Handshake
        {
            ProtocolVersion = 0x0102,
            FirmwareVersion = new FirmwareVersion(3, 4, 5),
            BuildType = PodBuildType.DevRelease,
        });

        Assert.Equal(new byte[] { 0x81, 0x02, 0x01, 3, 4, 5, 1 }, frame);
        Assert.True(ControlFrame.TryDecode<Handshake>(frame, out var decoded));
        Assert.Equal("3.4.5", decoded.FirmwareVersion.ToString());
        Assert.Equal(PodBuildType.DevRelease, decoded.BuildType);
    }

    [Theory]
    [InlineData(null, PodBuildType.Release)]
    [InlineData(0u, PodBuildType.Release)]
    [InlineData(1u, PodBuildType.DevRelease)]
    [InlineData(2u, PodBuildType.Debug)]
    [InlineData(7u, PodBuildType.Release)] // a value this code does not know is the side without developer features
    [InlineData(0x101u, PodBuildType.Release)]
    public void BuildType_FromWire_ReadsUnknownAsRelease(uint? value, PodBuildType expected)
    {
        Assert.Equal(expected, PodBuildTypes.FromWire(value));
        Assert.Equal(expected != PodBuildType.Release, expected.HasDevTools());
    }

    [Fact]
    public void HandshakeVersion_IsReadable_FromAnyLengthThatContainsIt()
    {
        // docs/service/16-pod-protocol.md §16.2 pinned prefix: a future Pod may append fields; an old one may carry fewer.
        byte[] future = [0x81, 0x07, 0x00, 1, 2, 3, 0xAA, 0xBB, 0xCC];
        byte[] minimal = [0x81, 0x09, 0x00];

        Assert.True(ControlFrame.TryReadHandshakeVersion(future, out var futureVersion));
        Assert.Equal(7, futureVersion);
        Assert.False(ControlFrame.TryDecode<Handshake>(future, out _)); // but not a well-formed v1 Handshake
        Assert.True(ControlFrame.TryReadHandshakeVersion(minimal, out var minimalVersion));
        Assert.Equal(9, minimalVersion);
        Assert.False(ControlFrame.TryReadHandshakeVersion([0x81, 0x01], out _));
        Assert.False(ControlFrame.TryReadHandshakeVersion([0x82, 0x01, 0x00], out _));
    }

    [Fact]
    public void AudioName_IsNullPadded_AndTruncatedOnACharacterBoundary()
    {
        var shortName = ControlFrame.Encode(new AudioName { Flow = AudioNameFlow.Capture, Alias = AudioAlias.FromString("Mic") });
        Assert.Equal(new byte[] { 0x06, 0x01, (byte)'M', (byte)'i', (byte)'c' }, shortName[..5]);
        Assert.All(shortName[5..], b => Assert.Equal(0, b));

        // 23 ASCII bytes + a 2-byte 'é' does not fit in 24: the whole character is dropped, never half of it.
        var alias = AudioAlias.FromString(new string('a', 23) + "é");
        Assert.Equal(new string('a', 23), AudioAlias.ToString(in alias));

        var exact = AudioAlias.FromString(new string('b', 30));
        Assert.Equal(new string('b', 24), AudioAlias.ToString(in exact));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(ProtocolInfo.MaxFrameSize + 1)]
    public void TryReadId_RejectsOutOfBoundsLength(int length)
    {
        var frame = new byte[length];
        if (length > 0)
        {
            frame[0] = (byte)ControlMessageId.ChangeStart;
        }

        Assert.False(ControlFrame.TryReadId(frame, out _));
    }

    [Fact]
    public void TryReadId_RejectsUnknownId() =>
        Assert.False(ControlFrame.TryReadId([0x7F], out _));

    [Fact]
    public void TryDecode_RequiresMatchingIdAndExactLength()
    {
        Assert.False(ControlFrame.TryDecode<VolumeChanged>(ControlFrame.Encode(new ChangeStart()), out _));
        Assert.False(ControlFrame.TryDecode<VolumeChanged>([0x82, 0x10], out _));
        Assert.False(ControlFrame.TryDecode<VolumeChanged>([0x82, 0x10, 0x27, 0x00], out _));
        Assert.True(ControlFrame.TryDecode<VolumeChanged>([0x82, 0x10, 0x27], out var volume));
        Assert.Equal(10000, volume.Volume);
        Assert.False(ControlFrame.TryDecode<ChangeEnd>([0x85, 0x00], out _));
    }
}
