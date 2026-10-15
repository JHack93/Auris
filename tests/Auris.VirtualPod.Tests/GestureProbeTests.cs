using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware.Core1;
using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod.Tests;

/// <summary>
/// GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8): every counter the Gestures page shows moves for
/// its own reason and no other, and the hub's Reset clears Core 1's half at once and Core 0's at its next poll.
/// </summary>
public class GestureProbeTests
{
    private static void Drag(FirmwareHarness pod, int from, int to)
    {
        pod.PressArc(from);
        pod.NowMs += 200;
        var (x, y) = PanelGeometry.ArcPoint(to);
        pod.Touch(x, y, true);
        pod.NowMs += 10;
        pod.ReleaseAt(x, y);
    }

    private static void Pull(FirmwareHarness pod, int toY = 400)
    {
        pod.Touch(233, 150, true);
        for (var i = 1; i <= 10; i++)
        {
            pod.NowMs += 10;
            pod.Touch(233, 150 + ((toY - 150) * i / 10), true);
        }

        pod.NowMs += 10;
        pod.Touch(233, toY, false);
    }

    [Fact]
    public void AnArcDragAndAMuteTap_AreBegunOnCore1_AndSentOnCore0()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();

        Drag(pod, 30, 60);
        pod.TapMute();

        var p = pod.Firmware.Core1.Main.Probe;
        Assert.Equal((1, 1, 1, 1), (p.ArcPresses, p.ArcBegun, p.MutePresses, p.MuteBegun));
        Assert.Equal(2, pod.Diag.ChangesSent);
        Assert.Equal(0, p.ArcUncontrollable + p.ArcRingFull + p.ArcDeadGap + p.DeltasRefused + p.MuteUncontrollable + p.MuteRingFull);
    }

    [Fact]
    public void RefusedPresses_CountTheirReason()
    {
        var pod = new FirmwareHarness();
        pod.Receive(new HandshakeRequest()); // live, but not told where it stands: not controllable
        pod.Receive(new StateSync { Volume = 5000, Flags = StateSyncFlags.Paired });
        pod.TakeSent();
        var p = pod.Firmware.Core1.Main.Probe;

        // Not paired to an available endpoint: the status view, so no press reaches the controls at all.
        pod.PressArc(50);
        pod.ReleaseAt(PanelGeometry.ArcPoint(50).X, PanelGeometry.ArcPoint(50).Y);
        Assert.Equal(0, p.ArcPresses);

        pod.BecomeLive();
        var (gx, gy) = PanelGeometry.SweepPoint(315); // deep in the dead gap
        pod.Touch(gx, gy, true);
        pod.Touch(gx, gy, false);
        Assert.Equal((1, 1, 0), (p.ArcPresses, p.ArcDeadGap, p.ArcBegun));

        // A full intent ring: the press is refused before the arc moves.
        pod.HostReading = false;
        for (var i = 0; i < 15; i++)
        {
            pod.Firmware.Intents.TryPush(new IntentEvent(IntentKind.ResyncRequest));
        }

        pod.Firmware.Core1Tick();
        pod.Firmware.Core1.QueueTouch(new TouchSample(PanelGeometry.ArcPoint(20).X, PanelGeometry.ArcPoint(20).Y, true, pod.NowMs));
        pod.Firmware.Core1Tick();
        Assert.Equal(1, p.ArcRingFull);
    }

    [Fact]
    public void APull_IsAMovedPressAndAPull_NotAToggle()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();

        Pull(pod);

        var p = pod.Firmware.Core1.Main.Probe;
        Assert.Equal((1, 1, 1, 0), (p.MutePresses, p.MuteMoved, p.MutePulls, p.MuteBegun));
        Assert.Equal(0, pod.Diag.ChangesSent);
    }

    [Fact]
    public void AvailabilityLostMidGesture_CountsTheSwallowedRest()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.PressArc(30);
        pod.Receive(new StateSync { Volume = 3000, Flags = StateSyncFlags.Paired }); // the endpoint went away
        pod.BecomeLive(3000);
        var (x, y) = PanelGeometry.ArcPoint(50);
        pod.NowMs += 200;
        pod.Touch(x, y, true);
        pod.ReleaseAt(x, y);

        Assert.True(pod.Diag.DiscardedSwallowed > 0);
    }

    [Fact]
    public void IntentsWithNoLink_CountAsDroppedForTheLink()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.Receive(new ServiceStopping());
        pod.Firmware.Intents.TryPush(new IntentEvent(IntentKind.ChangeStart));
        pod.Run();

        Assert.Equal(1, pod.Diag.DiscardedLink);
    }

    [Fact]
    public void Reset_ClearsBothHalves()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        Drag(pod, 30, 60);
        Pull(pod); // opens the panel; the hub is below it
        Assert.True(pod.Firmware.Core1.Panel.PressButton("dev"));
        Assert.True(pod.Firmware.Core1.Panel.DevToolsAction("gestures"));
        pod.Run();
        Assert.Equal(PanelPage.DevGestures, pod.Screen.Page);
        Assert.True(pod.Firmware.Core1.Panel.ClosePage());
        Assert.True(pod.Firmware.Core1.Panel.DevToolsAction("reset"));
        pod.Run();

        var p = pod.Firmware.Core1.Main.Probe;
        Assert.Equal(0, p.ArcPresses + p.ArcBegun + p.MutePresses + p.MuteMoved + p.MutePulls);
        Assert.Equal(0, pod.Diag.ChangesSent);
    }
}
