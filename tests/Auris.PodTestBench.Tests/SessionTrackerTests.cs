using Auris.Contracts.Protocol;
using Auris.PodTestBench.Session;

namespace Auris.PodTestBench.Tests;

public class SessionTrackerTests
{
    [Fact]
    public void Handshake_AtThisProtocol_IsActive_WithWhatThePodReported()
    {
        var wire = new Wire().Out(new HandshakeRequest()).InBytes(FakeTransport.Handshake());

        Assert.Equal(SessionPhase.Active, wire.Session.Phase);
        Assert.Equal("0.8.0", wire.Session.PodFirmwareVersion);
        Assert.Equal(PodBuildType.DevRelease, wire.Session.PodBuildType);
        Assert.False(wire.Session.PodLegacyHandshake);
        Assert.False(wire.Session.Controllable);
    }

    [Fact]
    public void Handshake_AtAnotherProtocol_IsIncompatible()
    {
        var wire = new Wire().Out(new HandshakeRequest()).InBytes(FakeTransport.Handshake(protocol: 3));

        Assert.Equal(SessionPhase.Incompatible, wire.Session.Phase);
        Assert.Equal((ushort)3, wire.Session.PodProtocolVersion);
    }

    [Fact]
    public void LegacyHandshake_ReadsAsRelease_LikeService()
    {
        var wire = new Wire().Out(new HandshakeRequest()).InBytes(FakeTransport.Handshake(protocol: 3)[..6]);

        Assert.True(wire.Session.PodLegacyHandshake);
        Assert.Equal(PodBuildType.Release, wire.Session.PodBuildType);
    }

    [Fact]
    public void Rejection_StandsWhenTheHandshakeArrivesAfterIt()
    {
        var wire = new Wire().Out(new HandshakeRequest()).Out(new HandshakeRejected { ExpectedProtocolVersion = 9 }).InBytes(FakeTransport.Handshake());

        Assert.Equal(SessionPhase.Rejected, wire.Session.Phase);
    }

    [Fact]
    public void FramesBeforeTheHandshake_AreCountedAsPreHandshake()
    {
        var wire = new Wire().Out(new HandshakeRequest()).In(new ChangeEnd()).InBytes(FakeTransport.Handshake());

        Assert.Equal(1, wire.Session.PreHandshakeFrames);
        Assert.Equal(0, wire.Session.Brackets);
    }

    [Fact]
    public void Brackets_AndAskedValues_AreTracked()
    {
        var wire = new Wire().Controllable().Bracket(new VolumeChanged { Volume = 5100 }, new VolumeChanged { Volume = 5300 });

        Assert.True(wire.Session.Controllable);
        Assert.Equal(1, wire.Session.Brackets);
        Assert.False(wire.Session.BracketOpen);
        Assert.Equal((ushort)5300, wire.Session.AskedVolume);
    }

    [Fact]
    public void TwoRequestsWithNoAnswer_InferUnanswered_UntilASync()
    {
        var wire = new Wire().Controllable().In(new ResyncRequest()).In(new ResyncRequest());
        Assert.True(wire.Session.PodUnansweredInferred);

        wire.Out(new StateSync { Volume = 1, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });
        Assert.False(wire.Session.PodUnansweredInferred);
        Assert.Equal(2, wire.Session.ResyncRequests);
    }

    [Fact]
    public void ANewHandshakeRequest_IsASessionBoundary()
    {
        var wire = new Wire().Controllable().In(new ChangeStart());
        Assert.True(wire.Session.BracketOpen);

        wire.Out(new HandshakeRequest());

        Assert.Equal(SessionPhase.Requested, wire.Session.Phase);
        Assert.False(wire.Session.BracketOpen);
        Assert.Null(wire.Session.SyncedFlags);
        Assert.Equal(2, wire.Session.Sessions);
    }
}
