using Auris.VirtualPod.Firmware;
using Auris.VirtualPod.Firmware.Core1;

namespace Auris.VirtualPod.Tests;

/// <summary>
/// docs/pod/05-touch-interaction.md §5.5: with the touch lock on, a press must be held still before the volume or the
/// mute may change, and the settings that drive it follow the user's rules (2026-12-05).
/// </summary>
public class TouchLockTests
{
    private static FirmwareHarness LivePod(int sliderHoldMs = 600, int muteHoldMs = 600)
    {
        var pod = new FirmwareHarness();
        pod.Firmware.Settings.SetSliderHoldMs(sliderHoldMs);
        pod.Firmware.Settings.SetMuteHoldMs(muteHoldMs);
        pod.Firmware.Settings.SetTouchLockOn(sliderHoldMs != 0 || muteHoldMs != 0);
        pod.BecomeLive();
        return pod;
    }

    /// <summary>A finger held still at one point for <paramref name="holdMs"/>, sampled every 10 ms.</summary>
    private static void HoldAt(FirmwareHarness pod, (int X, int Y) at, int holdMs)
    {
        pod.Touch(at.X, at.Y, true);
        for (var t = 10; t <= holdMs; t += 10)
        {
            pod.NowMs += 10;
            pod.Touch(at.X, at.Y, true);
        }
    }

    // ---------------------------------------------------------------- mute

    [Fact]
    public void Mute_ReleasedBeforeTheHoldTime_SendsNothing()
    {
        var pod = LivePod();

        HoldAt(pod, (PanelGeometry.Center, PanelGeometry.Center), 300);
        Assert.True(pod.Screen.MuteHoldPending);
        Assert.False(pod.Screen.MutePressed);
        pod.NowMs += 10;
        pod.ReleaseAt(PanelGeometry.Center, PanelGeometry.Center);

        Assert.Empty(pod.TakeSent());
        Assert.False(pod.Screen.Muted);
        Assert.Equal(1, pod.Firmware.Core1.Main.Probe.MuteHoldShort);
    }

    [Fact]
    public void Mute_HeldPastTheHoldTime_TogglesOnRelease()
    {
        var pod = LivePod();

        HoldAt(pod, (PanelGeometry.Center, PanelGeometry.Center), 600);
        Assert.True(pod.Screen.MutePressed);
        Assert.False(pod.Screen.MuteHoldPending);
        Assert.Empty(pod.TakeSent()); // armed, not yet toggled
        pod.NowMs += 10;
        pod.ReleaseAt(PanelGeometry.Center, PanelGeometry.Center);

        Assert.Equal(["ChangeStart", "MuteToggled Muted=1", "ChangeEnd"], pod.TakeSent());
        Assert.True(pod.Screen.Muted);
    }

    [Fact]
    public void Mute_ADownwardDrag_OpensThePanel_ArmedOrNot()
    {
        foreach (var heldMs in new[] { 100, 700 })
        {
            var pod = LivePod();
            HoldAt(pod, (PanelGeometry.Center, 150), heldMs);
            for (var y = 160; y <= 400; y += 20)
            {
                pod.NowMs += 10;
                pod.Touch(PanelGeometry.Center, y, true);
            }

            pod.NowMs += 10;
            pod.ReleaseAt(PanelGeometry.Center, 400);

            Assert.Equal(PanelState.Open, pod.Screen.Panel);
            Assert.Empty(pod.TakeSent());
            Assert.False(pod.Screen.Muted);
        }
    }

    [Fact]
    public void Mute_NotLocked_WhileTheSliderIs_TogglesOnATap()
    {
        var pod = LivePod(sliderHoldMs: 600, muteHoldMs: 0);
        pod.TapMute();
        Assert.Equal(["ChangeStart", "MuteToggled Muted=1", "ChangeEnd"], pod.TakeSent());
    }

    // ---------------------------------------------------------------- slider

    [Fact]
    public void Slider_MovedBeforeTheHoldTime_SendsNothing_AndStaysPut()
    {
        var pod = LivePod();
        var start = PanelGeometry.ArcPoint(50);
        var end = PanelGeometry.ArcPoint(90);

        HoldAt(pod, start, 200);
        pod.NowMs += 10;
        pod.Touch(end.X, end.Y, true);
        pod.NowMs += 600;
        pod.Touch(end.X, end.Y, true); // past the hold time, but the press was already dropped
        pod.NowMs += 10;
        pod.ReleaseAt(end.X, end.Y);

        Assert.Empty(pod.TakeSent());
        Assert.Equal(50, pod.Screen.VolumePercent);
        Assert.Equal(1, pod.Firmware.Core1.Main.Probe.ArcHoldDropped);
    }

    [Fact]
    public void Slider_HeldButNeverDragged_SendsNothing()
    {
        var pod = LivePod();
        var at = PanelGeometry.ArcPoint(80);

        HoldAt(pod, at, 700);
        Assert.True(pod.Screen.ArcArmed);
        pod.NowMs += 10;
        pod.ReleaseAt(at.X, at.Y);

        Assert.Empty(pod.TakeSent());
        Assert.Equal(50, pod.Screen.VolumePercent); // no jump to where the finger rested
        Assert.False(pod.Screen.ArcArmed);
    }

    [Fact]
    public void Slider_TheFirstDragAfterTheHold_JumpsToTheFinger_ThenFollows()
    {
        var pod = LivePod();
        var start = PanelGeometry.ArcPoint(80);

        HoldAt(pod, start, 600);
        Assert.Empty(pod.TakeSent());
        Assert.Equal(50, pod.Screen.VolumePercent);

        var moved = PanelGeometry.ArcPoint(85);
        pod.NowMs += 10;
        pod.Touch(moved.X, moved.Y, true); // past the tap limit: the volume jumps here and the bracket opens
        var further = PanelGeometry.ArcPoint(90);
        pod.NowMs += 200;
        pod.Touch(further.X, further.Y, true);
        pod.NowMs += 10;
        pod.ReleaseAt(further.X, further.Y);

        var sent = pod.TakeSent();
        Assert.Equal("ChangeStart", sent[0]);
        Assert.StartsWith("VolumeChanged Volume=8", sent[1]); // the finger's position, not the old 50
        Assert.Equal("ChangeEnd", sent[^1]);
        Assert.Equal(90, pod.Screen.VolumePercent);
    }

    [Fact]
    public void Slider_NotLocked_WhileTheMuteIs_JumpsOnPress()
    {
        var pod = LivePod(sliderHoldMs: 0, muteHoldMs: 600);
        pod.PressArc(80);
        Assert.Equal(["ChangeStart", "VolumeChanged Volume=8000"], pod.TakeSent());
    }

    [Fact]
    public void LockOff_KeepsTheTimes_AndTheControlsActAtOnce()
    {
        var pod = LivePod();
        pod.Firmware.Settings.SetTouchLockOn(false);

        pod.TapMute();
        Assert.Equal(["ChangeStart", "MuteToggled Muted=1", "ChangeEnd"], pod.TakeSent());
        Assert.Equal(600, pod.Firmware.Settings.Values.SliderHoldMs);
        Assert.Equal(600, pod.Firmware.Settings.Values.MuteHoldMs);
    }

    // ---------------------------------------------------------------- the icon

    [Fact]
    public void TheLockIcon_ShowsOnTheControlsOnly()
    {
        var pod = new FirmwareHarness();
        pod.Firmware.Settings.SetTouchLockOn(true);
        pod.Run();
        Assert.False(pod.Screen.TouchLockIcon); // a fault view: the big central icon, no lock icon

        pod.BecomeLive();
        Assert.True(pod.Screen.TouchLockIcon);

        pod.Firmware.Settings.SetTouchLockOn(false);
        pod.Run();
        Assert.False(pod.Screen.TouchLockIcon);
    }

    // ---------------------------------------------------------------- the settings' rules

    [Fact]
    public void TurningItOn_WithNeitherControlLocked_SetsBothToTheMiddleStep()
    {
        var settings = new FirmwareHarness().Firmware.Settings;
        Assert.False(settings.Values.TouchLockOn);
        Assert.Equal(0, settings.Values.SliderHoldMs);

        settings.SetTouchLockOn(true);

        Assert.True(settings.Values.TouchLockOn);
        Assert.Equal(PodSettingsValues.HoldDefaultMs, settings.Values.SliderHoldMs);
        Assert.Equal(PodSettingsValues.HoldDefaultMs, settings.Values.MuteHoldMs);
    }

    [Fact]
    public void BothTimesAtOff_TurnTheLockOff()
    {
        var settings = LivePod(400, 1000).Firmware.Settings;

        settings.SetSliderHoldMs(0);
        Assert.True(settings.Values.TouchLockOn); // the mute is still locked
        settings.SetMuteHoldMs(0);

        Assert.False(settings.Values.TouchLockOn);
    }

    [Fact]
    public void HoldTimes_SnapToTheOfferedSteps()
    {
        var settings = new FirmwareHarness().Firmware.Settings;
        Assert.Equal(400, settings.SetSliderHoldMs(350));
        Assert.Equal(1500, settings.SetMuteHoldMs(9000));
    }

    [Fact]
    public void TheButton_TapToggles_HoldOpensThePage_AndItSurvivesAReboot()
    {
        var pod = new FirmwareHarness();
        pod.Run();
        var panel = pod.Firmware.Core1.Panel;
        pod.Touch(233, 150, true);
        for (var y = 170; y <= 400; y += 23)
        {
            pod.NowMs += 10;
            pod.Touch(233, y, true);
        }

        pod.NowMs += 10;
        pod.Touch(233, 400, false);
        Assert.Equal(PanelState.Open, pod.Screen.Panel);

        Assert.True(panel.PressButton("touch-lock"));
        Assert.True(pod.Firmware.Settings.Values.TouchLockOn);
        Assert.True(panel.PressButton("touch-lock"));
        Assert.False(pod.Firmware.Settings.Values.TouchLockOn);

        Assert.True(panel.HoldButton("touch-lock"));
        Assert.Equal(PanelPage.TouchLock, panel.Page);
        Assert.True(panel.TapTouchLockSwitch());
        Assert.True(panel.SetSlider("lock-mute", 5));
        Assert.True(panel.ClosePage());
        panel.Close("test");
        pod.Run();

        var rebooted = new FirmwareHarness(flash: pod.Flash);
        var values = rebooted.Firmware.Settings.Values;
        Assert.True(values.TouchLockOn);
        Assert.Equal(600, values.SliderHoldMs);
        Assert.Equal(1500, values.MuteHoldMs);
    }
}
