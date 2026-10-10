using Auris.Contracts.Protocol;

namespace Auris.PodTestBench.Tests;

public class InvariantCheckerTests
{
    [Fact]
    public void InjectedAbsoluteTarget_IsNoViolation()
    {
        // The stale rule (an 800 bp step) reported this as a break: injections carry an absolute target (pod §8).
        var wire = new Wire().Controllable(volume: 2000).Out(new SetVolume { Volume = 7350 }).Bracket(new VolumeChanged { Volume = 7350 });

        Assert.Empty(wire.Rules);
        Assert.Equal(1, wire.Checker.InjectionsMatched);
    }

    [Fact]
    public void TouchJumps_AnyDistanceInWholePercents_AreNoViolation()
    {
        var wire = new Wire().Controllable(volume: 1000)
            .Bracket(new VolumeChanged { Volume = 7300 }, new VolumeChanged { Volume = 7200 }, new VolumeChanged { Volume = 0 });

        Assert.Empty(wire.Rules);
    }

    [Fact]
    public void AVolumeOffTheArcsResolution_ThatNoInjectionAskedFor_IsAViolation()
    {
        var wire = new Wire().Controllable().Bracket(new VolumeChanged { Volume = 3050 });

        Assert.Equal(["volume-granularity"], wire.Rules);
    }

    [Fact]
    public void VolumeAboveFullScale_IsAViolation()
    {
        var wire = new Wire().Controllable().Out(new SetVolume { Volume = 12000 }).Bracket(new VolumeChanged { Volume = 12000 });

        Assert.Equal(["volume-range"], wire.Rules);
    }

    [Fact]
    public void BracketStructure_Breaks_AreNamed()
    {
        var wire = new Wire().Controllable()
            .In(new VolumeChanged { Volume = 100 })        // no ChangeStart
            .In(new ChangeStart()).In(new ChangeStart())    // no ChangeEnd between
            .In(new MuteToggled { Muted = 1 }).In(new ChangeEnd())
            .In(new ChangeEnd())                            // nothing open
            .In(new ChangeStart()).In(new ChangeEnd());     // nothing inside

        Assert.Equal(["delta-outside-bracket", "nested-bracket", "unmatched-end", "empty-bracket"], wire.Rules);
    }

    [Fact]
    public void OneOrphanBeforeTheHandshake_IsExpected_ASecondIsNot()
    {
        var one = new Wire().Out(new HandshakeRequest()).In(new ChangeEnd()).InBytes(FakeTransport.Handshake());
        Assert.Empty(one.Rules);
        Assert.Equal(1, one.Checker.Orphans);

        var two = new Wire().Out(new HandshakeRequest()).In(new ChangeEnd()).In(new ResyncRequest()).InBytes(FakeTransport.Handshake());
        Assert.Equal(["pre-handshake"], two.Rules);
    }

    [Fact]
    public void ABracketBeforeTheSessionIsControllable_IsAViolation()
    {
        var wire = new Wire().Out(new HandshakeRequest()).InBytes(FakeTransport.Handshake())
            .Out(new StateSync { Flags = StateSyncFlags.Paired })
            .Bracket(new VolumeChanged { Volume = 100 });

        Assert.Equal(["not-controllable"], wire.Rules);
    }

    [Fact]
    public void AMuteToggleRepeatingTheDisplayedValue_IsAViolation_UnlessInjected()
    {
        var repeat = new Wire().Controllable(muted: 1).Bracket(new MuteToggled { Muted = 1 });
        Assert.Equal(["mute-repeat"], repeat.Rules);

        var injected = new Wire().Controllable(muted: 1).Out(new SetMute { Muted = 1 }).Bracket(new MuteToggled { Muted = 1 });
        Assert.Empty(injected.Rules);
    }

    [Fact]
    public void AToggleFromTheValueBeforeAFilteredConfirmation_IsARace_NotAViolation()
    {
        // The Pod opened its bracket before the confirmation reached it and filtered it (pod §2.9).
        var wire = new Wire().Controllable(muted: 0)
            .Out(new StateSync { Muted = 1, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable })
            .Bracket(new MuteToggled { Muted = 1 });

        Assert.Empty(wire.Rules);
        Assert.Equal(1, wire.Checker.FilterRaces);
    }

    [Fact]
    public void Confirmations_AreCheckedOnlyWhileExpected()
    {
        var wire = new Wire().Controllable();
        wire.Checker.ExpectConfirmations = true;

        wire.Bracket(new VolumeChanged { Volume = 4000 })
            .Out(new StateSync { Volume = 4000, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable })
            .Bracket(new VolumeChanged { Volume = 4500 })
            .Out(new StateSync { Volume = 4400, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });

        Assert.Equal(["confirmation"], wire.Rules);
    }

    [Fact]
    public void ADisabledRule_ReportsNothing()
    {
        var wire = new Wire();
        wire.Checker.Enable("volume-granularity", false);

        wire.Controllable().Bracket(new VolumeChanged { Volume = 3050 });

        Assert.Empty(wire.Rules);
        Assert.Throws<BenchException>(() => wire.Checker.Enable("no-such-rule", false));
    }
}
