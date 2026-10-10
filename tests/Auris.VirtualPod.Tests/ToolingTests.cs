using Auris.Contracts.Protocol;
using Auris.VirtualPod.Client;
using Auris.VirtualPod.Firmware.Core1;

namespace Auris.VirtualPod.Tests;

/// <summary>The pieces around the firmware: the frame formatter every trace line uses, and the gesture geometry.</summary>
public class ToolingTests
{
    [Theory]
    [InlineData(new byte[] { 0x02, 0x10, 0x27, 0x01, 0x03 }, "StateSync Volume=10000 Muted=1 Flags=Paired, AudioAvailable")]
    [InlineData(new byte[] { 0x05, 0x01, 0x00 }, "HandshakeRejected ExpectedProtocolVersion=1")]
    [InlineData(new byte[] { 0x01 }, "HandshakeRequest")]
    [InlineData(new byte[] { 0x87 }, "EnterLoaderAck")]
    [InlineData(new byte[] { 0x81, 0x04, 0x00, 0x00, 0x08, 0x00, 0x01 }, "Handshake ProtocolVersion=4 FirmwareVersion=0.8.0 BuildType=DevRelease")]
    [InlineData(new byte[] { 0x02, 0x10 }, "StateSync <wrong length 2: 02 10>")]
    [InlineData(new byte[] { 0x7E, 0x01 }, "<malformed 2 bytes: 7E 01>")]
    public void Formatter_DescribesValidAndInvalidFrames(byte[] frame, string expected) =>
        Assert.Equal(expected, ControlFrameFormatter.Describe(frame));

    [Fact]
    public void Formatter_KnowsEveryMessageInTheCatalog()
    {
        foreach (var id in Enum.GetValues<ControlMessageId>())
        {
            Assert.DoesNotContain("wrong length", ControlFrameFormatter.Describe([(byte)id, .. new byte[PayloadSize(id)]]));
        }
    }

    [Fact]
    public void ArcPoint_IsReadBackAsExactlyThatPercent_ForEveryValue()
    {
        for (var percent = 0; percent <= 100; percent++)
        {
            var pod = new FirmwareHarness();
            pod.BecomeLive();
            pod.PressArc(percent);
            Assert.Equal(percent, pod.Screen.VolumePercent);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ArcPoint_FollowsTheOrientation(int quarterTurns)
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.Firmware.Settings.SetOrientation(quarterTurns);
        var (x, y) = PanelGeometry.ToPhysical(PanelGeometry.ArcPoint(25), quarterTurns);
        pod.Touch(x, y, true);
        Assert.Equal(25, pod.Screen.VolumePercent);
    }

    private static int PayloadSize(ControlMessageId id) => id switch
    {
        ControlMessageId.StateSync => StateSync.PayloadSize,
        ControlMessageId.SetVolume => SetVolume.PayloadSize,
        ControlMessageId.SetMute => SetMute.PayloadSize,
        ControlMessageId.HandshakeRejected => HandshakeRejected.PayloadSize,
        ControlMessageId.AudioName => AudioName.PayloadSize,
        ControlMessageId.PodName => PodName.PayloadSize,
        ControlMessageId.Handshake => Handshake.PayloadSize,
        ControlMessageId.VolumeChanged => VolumeChanged.PayloadSize,
        ControlMessageId.MuteToggled => MuteToggled.PayloadSize,
        _ => 0,
    };
}
