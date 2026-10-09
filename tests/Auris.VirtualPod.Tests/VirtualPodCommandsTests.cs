using Auris.Contracts.Protocol;
using Auris.VirtualPod.Client;

namespace Auris.VirtualPod.Tests;

/// <summary>docs/service/09-debug-bridge.md §9.1 — the console command catalog is a literal 1:1 surface onto the wire.</summary>
public class VirtualPodCommandsTests
{
    private static byte[] Frame(string line)
    {
        Assert.True(VirtualPodCommands.TryParse(line, out var command, out var error), error);
        Assert.Equal(VirtualPodCommandKind.Send, command.Kind);
        return command.Frame!;
    }

    [Fact]
    public void EachMessageCommand_EncodesExactlyThatMessage()
    {
        Assert.Equal(ControlFrame.Encode(new Handshake { ProtocolVersion = 1, FirmwareVersion = new FirmwareVersion(2, 3, 4) }), Frame("Handshake 1 2.3.4"));
        Assert.Equal(
            ControlFrame.Encode(new Handshake { ProtocolVersion = 4, FirmwareVersion = new FirmwareVersion(0, 8, 0), BuildType = PodBuildType.DevRelease }),
            Frame("Handshake 4 0.8.0 devrelease"));
        Assert.Equal(ControlFrame.Encode(new ChangeStart()), Frame("ChangeStart"));
        Assert.Equal(ControlFrame.Encode(new VolumeChanged { Volume = 2500 }), Frame("VolumeChanged 2500"));
        Assert.Equal(ControlFrame.Encode(new MuteToggled { Muted = 1 }), Frame("MuteToggled on"));
        Assert.Equal(ControlFrame.Encode(new MuteToggled { Muted = 0 }), Frame("MuteToggled OFF"));
        Assert.Equal(ControlFrame.Encode(new ChangeEnd()), Frame("changeend")); // case-insensitive
        Assert.Equal(ControlFrame.Encode(new ResyncRequest()), Frame("ResyncRequest"));
    }

    [Theory]
    [InlineData("raw 82 10 27", new byte[] { 0x82, 0x10, 0x27 })]
    [InlineData("raw 821027", new byte[] { 0x82, 0x10, 0x27 })]
    [InlineData("RAW 0x82 0x10", new byte[] { 0x82, 0x10 })]
    [InlineData("raw ff", new byte[] { 0xFF })]
    public void Raw_SendsExactlyTheGivenBytes_EvenMalformedOnes(string line, byte[] expected) =>
        Assert.Equal(expected, Frame(line));

    [Fact]
    public void LeadingByteOrderMark_FromAPipedScript_IsIgnored() =>
        Assert.Equal(ControlFrame.Encode(new ChangeStart()), Frame("﻿ChangeStart"));

    [Fact]
    public void OutOfRangeWireValues_AreAllowed_OnPurpose() =>
        Assert.Equal(ControlFrame.Encode(new VolumeChanged { Volume = 65535 }), Frame("VolumeChanged 65535"));

    [Theory]
    [InlineData("Handshake 1")]
    [InlineData("Handshake 1 2.3")]
    [InlineData("Handshake x 1.0.0")]
    [InlineData("Handshake 1 1.0.300")]
    [InlineData("VolumeChanged")]
    [InlineData("VolumeChanged -1")]
    [InlineData("VolumeChanged 70000")]
    [InlineData("MuteToggled maybe")]
    [InlineData("ChangeStart now")]
    [InlineData("raw")]
    [InlineData("raw 8")]
    [InlineData("raw zz")]
    [InlineData("volume 42")] // no convenience commands (docs/service/09-debug-bridge.md §9.1)
    public void InvalidLines_AreRejectedWithAMessage(string line)
    {
        Assert.False(VirtualPodCommands.TryParse(line, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("status", VirtualPodCommandKind.Status)]
    [InlineData("exit", VirtualPodCommandKind.Disconnect)]
    [InlineData("disconnect", VirtualPodCommandKind.Disconnect)]
    [InlineData("help", VirtualPodCommandKind.Help)]
    [InlineData("   ", VirtualPodCommandKind.Empty)]
    public void LocalCommands_HaveNoWireEffect(string line, VirtualPodCommandKind kind)
    {
        Assert.True(VirtualPodCommands.TryParse(line, out var command, out _));
        Assert.Equal(kind, command.Kind);
        Assert.Null(command.Frame);
    }

    [Theory]
    [InlineData(new byte[] { 0x02, 0x10, 0x27, 0x01, 0x03 }, "StateSync Volume=10000 Muted=1 Flags=Paired, AudioAvailable")]
    [InlineData(new byte[] { 0x05, 0x01, 0x00 }, "HandshakeRejected ExpectedProtocolVersion=1")]
    [InlineData(new byte[] { 0x01 }, "HandshakeRequest")]
    [InlineData(new byte[] { 0x86 }, "ResyncRequest")]
    [InlineData(new byte[] { 0x02, 0x10 }, "StateSync <wrong length 2: 02 10>")]
    [InlineData(new byte[] { 0x7E, 0x01 }, "<malformed 2 bytes: 7E 01>")]
    public void Formatter_DescribesValidAndInvalidFrames(byte[] frame, string expected) =>
        Assert.Equal(expected, ControlFrameFormatter.Describe(frame));

    [Fact]
    public void Formatter_DecodesAudioName()
    {
        var frame = ControlFrame.Encode(new AudioName { Flow = AudioNameFlow.Render, Alias = AudioAlias.FromString("Speakers") });
        Assert.Equal("AudioName Flow=Render Alias=\"Speakers\"", ControlFrameFormatter.Describe(frame));
    }
}
