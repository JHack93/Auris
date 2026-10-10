using Auris.VirtualPod.Firmware;
using Auris.VirtualPod.Firmware.Core1;

namespace Auris.VirtualPod.Tests;

/// <summary>docs/pod/04-display-rendering.md §4.11: the pull, live settings, one commit when the panel settles hidden.</summary>
public class SettingsPanelTests
{
    private static void Drag(FirmwareHarness pod, (int X, int Y) from, (int X, int Y) to, int steps = 10, int periodMs = 10)
    {
        pod.Touch(from.X, from.Y, true);
        for (var i = 1; i <= steps; i++)
        {
            pod.NowMs += periodMs;
            pod.Touch(from.X + ((to.X - from.X) * i / steps), from.Y + ((to.Y - from.Y) * i / steps), true);
        }

        pod.NowMs += periodMs;
        pod.Touch(to.X, to.Y, false);
    }

    [Fact]
    public void ADownwardDrag_FromTheMuteDisc_OpensThePanel_WithoutToggling()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();

        Drag(pod, (233, 150), (233, 400));

        Assert.Equal(PanelState.Open, pod.Screen.Panel);
        Assert.Empty(pod.TakeSent());
        Assert.False(pod.Screen.Muted);
    }

    [Fact]
    public void ASidewaysDrag_DoesNotOpenIt()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        Drag(pod, (150, 233), (320, 250));
        Assert.Equal(PanelState.Hidden, pod.Screen.Panel);
    }

    [Fact]
    public void ThePanelOpens_FromAFaultView_Too()
    {
        var pod = new FirmwareHarness();
        pod.Run(); // no Service: the status view
        Drag(pod, (233, 150), (233, 400));
        Assert.Equal(PanelState.Open, pod.Screen.Panel);
    }

    [Fact]
    public void Settings_ApplyLive_AndReachFlashOnce_WhenThePanelCloses()
    {
        var pod = new FirmwareHarness();
        pod.Run();
        Drag(pod, (233, 150), (233, 400));

        var panel = pod.Firmware.Core1.Panel;
        Assert.True(panel.PressButton("display"));
        Assert.True(panel.SetSlider("brightness", 40));
        Assert.True(panel.SetSlider("brightness", 45));
        Assert.True(panel.ClosePage());
        Assert.True(panel.PressButton("rotate"));
        pod.Run();
        Assert.Equal(45, pod.Screen.Settings.Brightness);
        Assert.Equal(0, pod.Flash.Writes);

        // Rotated a quarter-turn: an upward swipe on the UI is a leftward one on the physical panel.
        var from = PanelGeometry.ToPhysical((233, 330), 1);
        var to = PanelGeometry.ToPhysical((233, 60), 1);
        Drag(pod, from, to);

        Assert.Equal(PanelState.Hidden, pod.Screen.Panel);
        Assert.Equal(1, pod.Flash.Writes);
        Assert.Equal(new PodSettingsValues { Brightness = 45, Orientation = 1 }, pod.Flash.Stored);

        // And they survive a reboot.
        var rebooted = new FirmwareHarness(flash: pod.Flash);
        Assert.Equal(45, rebooted.Firmware.Settings.Values.Brightness);
    }

    [Fact]
    public void LanguagePick_ChangesTheStatusText()
    {
        var pod = new FirmwareHarness();
        pod.Run();
        Drag(pod, (233, 150), (233, 400));
        var panel = pod.Firmware.Core1.Panel;
        panel.PressButton("language");
        Assert.True(panel.SelectLanguage(PodLanguages.Italian));
        pod.Run();
        Assert.Equal("Nessun servizio", pod.Screen.StatusText);
    }
}
