using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware;
using Auris.VirtualPod.Firmware.Core1;

namespace Auris.VirtualPod.Tests;

/// <summary>
/// docs/pod/08-open-product-decisions.md §8: a gesture the user would expect to count must reach the wire as exactly one
/// bracket, under a continuous inbound StateSync feed, settings-panel closes and short host stalls — a seeded random
/// script, as the 2026-10-15 bench runs were by hand. The harness plays both cores in lockstep and its panel settles
/// instantly, so this holds the logic (rings, backpressure, discard paths, gesture recognition), not cross-core timing.
/// </summary>
public class GestureStressTests
{
    private const int FeedPeriodMs = 15;
    private const int SamplePeriodMs = 10;
    private const ushort FeedStep = 100;
    private const StateSyncFlags Live = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable;

    private sealed class Rig(int seed)
    {
        public FirmwareHarness Pod { get; } = new();
        public Random Rng { get; } = new(seed);

        private long _nextFeedAt;
        private ushort _feedVolume = 5000;
        private bool _feedUp = true;
        private bool _bracketOpen;
        private ushort? _bracketLast;
        private bool? _bracketMuted;
        private bool _muted;
        public int Brackets { get; private set; }
        public List<string> Recent { get; } = [];
        public List<string> Faults { get; } = [];

        public void Start()
        {
            Pod.BecomeLive(_feedVolume, flags: Live);
            _nextFeedAt = Pod.NowMs + FeedPeriodMs;
        }

        /// <summary>Lets <paramref name="ms"/> pass in 5 ms ticks, feeding as Service would and checking the wire.</summary>
        public void Pass(int ms)
        {
            for (var t = 0; t < ms; t += 5)
            {
                Pod.Advance(5);
                Drain();
                if (Pod.NowMs >= _nextFeedAt)
                {
                    _nextFeedAt += FeedPeriodMs;
                    if (!_bracketOpen) // an external change during a bracket is held for its resync, as Service does
                    {
                        _feedVolume = Step(_feedVolume);
                        Pod.Receive(new StateSync { Volume = _feedVolume, Muted = _muted ? (byte)1 : (byte)0, Flags = Live });
                        Drain();
                    }
                }
            }
        }

        public void Touch(int x, int y, bool pressed)
        {
            Pod.Touch(x, y, pressed);
            Drain();
            Pass(SamplePeriodMs);
        }

        private ushort Step(ushort v)
        {
            if (v >= 9000) _feedUp = false;
            if (v <= 1000) _feedUp = true;
            return (ushort)(_feedUp ? v + FeedStep : v - FeedStep);
        }

        private void Drain()
        {
            foreach (var f in Pod.TakeSent())
            {
                Recent.Add($"{Pod.NowMs,8} {f}");
                if (Recent.Count > 80) Recent.RemoveAt(0);
                var name = f.Split(' ')[0];
                switch (name)
                {
                    case "ChangeStart":
                        if (_bracketOpen) Faults.Add($"nested ChangeStart at {Pod.NowMs}");
                        _bracketOpen = true;
                        _bracketLast = null;
                        _bracketMuted = null;
                        break;
                    case "VolumeChanged":
                        if (!_bracketOpen) Faults.Add($"VolumeChanged outside a bracket at {Pod.NowMs}");
                        _bracketLast = ushort.Parse(f.Split('=')[1]);
                        break;
                    case "MuteToggled":
                        if (!_bracketOpen) Faults.Add($"MuteToggled outside a bracket at {Pod.NowMs}");
                        _bracketMuted = f.EndsWith("=1");
                        break;
                    case "ChangeEnd":
                        if (!_bracketOpen) Faults.Add($"ChangeEnd without a bracket at {Pod.NowMs}");
                        _bracketOpen = false;
                        Brackets++;
                        // Service's resync: the gesture's value, with any held external change folded in (the feed's own).
                        if (_bracketLast is { } v) _feedVolume = v;
                        if (_bracketMuted is { } m) _muted = m;
                        Pod.Receive(new StateSync { Volume = _feedVolume, Muted = _muted ? (byte)1 : (byte)0, Flags = Live });
                        break;
                    case "ResyncRequest":
                        Pod.Receive(new StateSync { Volume = _feedVolume, Muted = _muted ? (byte)1 : (byte)0, Flags = Live });
                        break;
                }
            }
        }

        public bool BracketOpen => _bracketOpen;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void EveryExpectedGesture_IsOneBracket_UnderFeedPanelClosesAndStalls(int seed)
    {
        var rig = new Rig(seed);
        rig.Start();
        rig.Pass(100);
        var actions = 0;
        var expected = 0;
        var flashWrites = 0;
        var lostAt = new List<string>();
        var lastCloseAt = long.MinValue;

        for (var i = 0; i < 2000; i++)
        {
            rig.Recent.Add($"{rig.Pod.NowMs,8} --- action #{i}");
            var before = rig.Brackets;
            var kind = rig.Rng.Next(100);
            var expectBracket = false;
            string label;

            if (kind < 45)
            {
                label = ArcDrag(rig);
                expectBracket = true;
            }
            else if (kind < 60)
            {
                label = "mute tap";
                rig.Touch(PanelGeometry.Center, PanelGeometry.Center, true);
                rig.Pod.NowMs += 60;
                rig.Touch(PanelGeometry.Center, PanelGeometry.Center, false);
                expectBracket = true;
            }
            else if (kind < 70)
            {
                label = "pull opened and released short";
                PullAndClose(rig, change: false);
            }
            else if (kind < 90)
            {
                label = "panel change and close";
                if (PullAndClose(rig, change: true)) flashWrites++;
                lastCloseAt = rig.Pod.NowMs;
                // The case the bench lost: a drag right after the close.
                rig.Pass(rig.Rng.Next(0, 6) * 5);
                label += " + " + ArcDrag(rig);
                expectBracket = true;
            }
            else
            {
                label = "host stall";
                rig.Pod.HostReading = false;
                rig.Pass(rig.Rng.Next(1, 10) * 5);
                if (rig.Rng.Next(2) == 0) label += " + " + ArcDrag(rig); // a gesture during the stall
                else label += " (idle)";
                expectBracket = label.Contains("arc");
                rig.Pod.HostReading = true;
            }

            rig.Recent.Add($"{rig.Pod.NowMs,8} --- #{i} was {label}");
            rig.Pass(40);
            actions++;
            var got = rig.Brackets - before;
            if (expectBracket) expected++;
            if (got != (expectBracket ? 1 : 0))
            {
                lostAt.Add($"#{i} {label}: {got} bracket(s), {rig.Pod.NowMs - lastCloseAt} ms after the last close; last frames:\n  " +
                           string.Join("\n  ", rig.Recent.TakeLast(12)));
            }

            Assert.True(rig.Faults.Count == 0, $"seed {seed}, #{i} {label}: {string.Join("; ", rig.Faults)}; last frames:\n  " +
                                               string.Join("\n  ", rig.Recent.TakeLast(60)));
        }

        Assert.False(rig.BracketOpen);
        Assert.True(lostAt.Count == 0, $"seed {seed}: {lostAt.Count} of {expected} expected gestures wrong\n" + string.Join("\n", lostAt.Take(5)));
        Assert.Equal(flashWrites, rig.Pod.Flash.Writes);

        // The gesture probe agrees with the wire: every bracket begun on Core 1 was sent by Core 0 and seen by the host.
        var probe = rig.Pod.Firmware.Core1.Main.Probe;
        Assert.Equal(rig.Brackets, Math.Min(probe.ArcBegun + probe.MuteBegun, ushort.MaxValue));
        Assert.Equal(Math.Min(rig.Brackets, ushort.MaxValue), rig.Pod.Diag.ChangesSent);
    }

    private static string ArcDrag(Rig rig)
    {
        var from = rig.Rng.Next(0, 101);
        var to = Math.Clamp(from + rig.Rng.Next(-40, 41), 0, 100);
        var steps = rig.Rng.Next(1, 15);
        var (x0, y0) = PanelGeometry.ArcPoint(from);
        rig.Touch(x0, y0, true);
        for (var s = 1; s <= steps; s++)
        {
            var (x, y) = PanelGeometry.ArcPoint(from + ((to - from) * s / steps));
            rig.Touch(x, y, true);
        }

        var (x1, y1) = PanelGeometry.ArcPoint(to);
        rig.Touch(x1, y1, false);
        return $"arc {from}->{to} in {steps}";
    }

    /// <summary>Opens the panel with a pull from the mute disc, optionally changes brightness, swipes it closed. Returns whether a setting changed.</summary>
    private static bool PullAndClose(Rig rig, bool change)
    {
        Drag(rig, (233, 150), (233, 400));
        var panel = rig.Pod.Firmware.Core1.Panel;
        var changed = false;
        if (rig.Pod.Screen.Panel == PanelState.Open && change)
        {
            var target = rig.Pod.Screen.Settings.Brightness == 40 ? 60 : 40;
            Assert.True(panel.PressButton("display"));
            Assert.True(panel.SetSlider("brightness", target));
            Assert.True(panel.ClosePage());
            changed = true;
        }

        Drag(rig, (233, 330), (233, 60));
        Assert.Equal(PanelState.Hidden, rig.Pod.Screen.Panel);
        return changed;
    }

    private static void Drag(Rig rig, (int X, int Y) from, (int X, int Y) to, int steps = 10)
    {
        rig.Touch(from.X, from.Y, true);
        for (var i = 1; i <= steps; i++)
        {
            rig.Touch(from.X + ((to.X - from.X) * i / steps), from.Y + ((to.Y - from.Y) * i / steps), true);
        }

        rig.Touch(to.X, to.Y, false);
    }
}
