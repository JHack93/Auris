using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware.Board;
using Auris.VirtualPod.Firmware.Core1;
using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod.Tests;

/// <summary>
/// docs/pod/04-display-rendering.md §4.9: Core 0 records the dev-tools telemetry from boot, takes both rings' peaks
/// itself, and stops, restarts and resets on the page's request; a Release build records nothing.
/// </summary>
public class DevToolsTests
{
    private static void OpenDevTools(FirmwareHarness pod)
    {
        pod.Touch(233, 150, true);
        for (var i = 1; i <= 10; i++)
        {
            pod.NowMs += 10;
            pod.Touch(233, 150 + (25 * i), true);
        }

        pod.NowMs += 10;
        pod.Touch(233, 400, false);
        Assert.True(pod.Firmware.Core1.Panel.PressButton("dev"));
        pod.Run();
        Assert.Equal(PanelPage.DevTools, pod.Screen.Page);
    }

    /// <summary>Service → Pod without running Core 1, so injections pile up in the ring.</summary>
    private static void ReceiveOnCore0Only<T>(FirmwareHarness pod, T message)
        where T : unmanaged, IControlMessage
    {
        pod.Firmware.OnControlTransfer(ControlFrame.Encode(in message));
        pod.Firmware.Core0Poll();
    }

    [Fact]
    public void BothRingPeaks_AreTakenOnCore0_AndSurviveTheDrain()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();

        for (ushort v = 1; v <= 3; v++)
        {
            ReceiveOnCore0Only(pod, new SetVolume { Volume = (ushort)(v * 1000) });
        }

        for (var i = 0; i < 4; i++)
        {
            pod.Firmware.Intents.TryPush(new IntentEvent(IntentKind.ChangeStart));
        }

        pod.Firmware.Core0Poll();
        Assert.Equal(3, pod.Diag.InjectPeak);
        Assert.Equal(4, pod.Diag.IntentPeak);

        pod.Run();
        Assert.Equal(0, pod.Diag.InjectUsed);
        Assert.Equal(3, pod.Diag.InjectPeak);
    }

    [Fact]
    public void Reset_ClearsEverythingCore0Records_AtItsNextPoll()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        ReceiveOnCore0Only(pod, new SetVolume { Volume = 1000 });
        ReceiveOnCore0Only(pod, new SetVolume { Volume = 2000 });
        pod.Run();
        pod.HostReading = false;
        for (var i = 0; i < 20; i++)
        {
            pod.Firmware.Intents.TryPush(new IntentEvent(IntentKind.ChangeStart));
            pod.Run();
        }

        ReceiveOnCore0Only(pod, new StateSync { Volume = 2000, Flags = StateSyncFlags.Paired }); // intents wait in the ring; Core 0's own ChangeEnd is what drops
        pod.Run();

        Assert.Equal(2, pod.Diag.InjectPeak);
        Assert.NotEqual(0u, pod.Diag.RxCount);
        Assert.NotEqual(0u, pod.Diag.TxDropped);
        pod.HostReading = true; // the intents still waiting in the ring drain, so the ring is empty when the peaks reset
        pod.Run();

        OpenDevTools(pod);
        Assert.True(pod.Firmware.Core1.Panel.DevToolsAction("reset"));
        pod.Run();

        Assert.Equal(0, pod.Diag.InjectPeak);
        Assert.Equal(0, pod.Diag.IntentPeak);
        Assert.Equal(0u, pod.Diag.RxCount);
        Assert.Equal(0u, pod.Diag.TxDropped);
        Assert.Equal(0u, pod.Diag.TxDroppedSession);
    }

    [Fact]
    public void Reset_WhileStopped_StillShowsTheClearedFigures()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        OpenDevTools(pod);
        Assert.True(pod.Firmware.Core1.Panel.DevToolsAction("record"));
        Assert.True(pod.Firmware.Core1.Panel.DevToolsAction("reset"));
        pod.Run();
        Assert.Equal(0u, pod.Diag.RxCount);
    }

    [Fact]
    public void Stopping_PausesTheDropCounts_Too()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        OpenDevTools(pod);
        Assert.True(pod.Firmware.Core1.Panel.DevToolsAction("record"));
        pod.HostReading = false;
        for (var i = 0; i < 20; i++)
        {
            pod.Firmware.Intents.TryPush(new IntentEvent(IntentKind.ChangeStart));
            pod.Run();
        }

        Assert.Equal(0u, pod.Firmware.Link.TxDropped);
    }

    [Fact]
    public void StoppingRecording_FreezesCore0sFigures_AndStartingResumesThem()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        var before = pod.Diag.RxCount;
        Assert.NotEqual(0u, before);

        OpenDevTools(pod);
        Assert.True(pod.Firmware.Core1.Panel.DevToolsAction("record"));
        Assert.False(pod.Firmware.DiagControl.Recording);
        pod.Receive(new StateSync { Volume = 4000, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });
        Assert.Equal(before, pod.Diag.RxCount);

        Assert.True(pod.Firmware.Core1.Panel.DevToolsAction("record"));
        pod.Receive(new StateSync { Volume = 5000, Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable });
        Assert.Equal(before + 1, pod.Diag.RxCount);
        Assert.Equal(ControlMessageId.StateSync, pod.Diag.LastRxId);
    }

    [Fact]
    public void TheControls_OnlyWorkOnTheHub()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        Assert.False(pod.Firmware.Core1.Panel.DevToolsAction("reset"));

        OpenDevTools(pod);
        Assert.True(pod.Firmware.Core1.Panel.DevToolsAction("link"));
        Assert.False(pod.Firmware.Core1.Panel.DevToolsAction("reset")); // on a page, not the hub
        Assert.False(pod.Firmware.Core1.Panel.DevToolsAction("freeze"));
    }

    [Fact]
    public void Freeze_HoldsAcrossPages_AndLeavesRecordingAlone()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        OpenDevTools(pod);
        var panel = pod.Firmware.Core1.Panel;

        Assert.True(panel.DevToolsAction("freeze"));
        Assert.True(panel.Frozen);
        Assert.True(pod.Firmware.DiagControl.Recording);

        Assert.True(panel.DevToolsAction("system"));
        Assert.True(panel.ClosePage());
        Assert.True(panel.Frozen);

        Assert.True(panel.DevToolsAction("freeze"));
        Assert.False(panel.Frozen);
    }

    [Theory]
    [InlineData("link", PanelPage.DevLink)]
    [InlineData("input", PanelPage.DevInput)]
    [InlineData("draw", PanelPage.DevDraw)]
    [InlineData("system", PanelPage.DevSystem)]
    [InlineData("bench", PanelPage.BenchConfirm)]
    public void AHubPage_ClosesBackToTheHub_AndTheHubToThePanel(string button, PanelPage page)
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        OpenDevTools(pod);
        var panel = pod.Firmware.Core1.Panel;

        Assert.True(panel.DevToolsAction(button));
        Assert.Equal(page, panel.Page);

        Assert.True(panel.ClosePage());
        Assert.Equal(PanelPage.DevTools, panel.Page);
        Assert.Equal(PanelState.Page, panel.State);

        Assert.True(panel.ClosePage());
        Assert.Equal(PanelPage.None, panel.Page);
        Assert.Equal(PanelState.Open, panel.State);
    }

    [Fact]
    public void AReleaseBuild_HasNoDevButton_AndRecordsNothing()
    {
        var pod = new FirmwareHarness(PodBuildType.Release);
        pod.BecomeLive();

        Assert.DoesNotContain("dev", pod.Firmware.Core1.Panel.Buttons);
        Assert.Equal(0u, pod.Diag.RxCount);
        Assert.Null(pod.Diag.LastRxId);
    }
}
