using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware;
using Auris.VirtualPod.Firmware.Core1;
using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod.Tests;

/// <summary>
/// The emulated firmware against the rules of src/Auris.Pod/src/control_link.c, core1_main.c and ui/main_screen.c
/// (docs/pod/02-usb-transport.md §2.7–§2.8, docs/service/16-pod-protocol.md §16.2–§16.6).
/// </summary>
public class FirmwareTests
{
    private const StateSyncFlags Live = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable;

    [Fact]
    public void HandshakeRequest_IsAnsweredAutomatically_WithTheBuildsIdentity()
    {
        var pod = new FirmwareHarness();
        pod.Run();
        Assert.Equal(ScreenView.NoService, pod.Screen.View);

        pod.Receive(new HandshakeRequest());

        Assert.Equal(["Handshake ProtocolVersion=7 FirmwareVersion=0.8.0 BuildType=DevRelease"], pod.TakeSent());
        Assert.Equal(PodLinkState.Active, pod.Mirror.LinkState);
        Assert.Equal(ScreenView.Connecting, pod.Screen.View); // not told yet is the rest of the handshake
    }

    [Theory]
    [InlineData(StateSyncFlags.None, ScreenView.NoPairing)]
    [InlineData(StateSyncFlags.Paired, ScreenView.NoEndpoint)]
    [InlineData(StateSyncFlags.AudioAvailable, ScreenView.NoPairing)]
    [InlineData(Live, ScreenView.Controls)]
    public void StateSyncFlags_DecideTheView(StateSyncFlags flags, ScreenView view)
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive(flags: flags);
        Assert.Equal(view, pod.Screen.View);
    }

    [Fact]
    public void MuteTap_SendsADiscreteBracket_AndHoldsTheValueUntilConfirmed()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive(muted: false);

        pod.TapMute();

        Assert.Equal(["ChangeStart", "MuteToggled Muted=1", "ChangeEnd"], pod.TakeSent());
        Assert.True(pod.Screen.Muted); // provisional
        Assert.False(pod.Mirror.Muted); // the mirror moves only on a StateSync
        Assert.Equal(PodSyncState.Pending, pod.Mirror.SyncState);

        pod.Receive(new StateSync { Volume = 5000, Muted = 1, Flags = Live });
        Assert.Equal(PodSyncState.Confirmed, pod.Mirror.SyncState);
        Assert.True(pod.Screen.Muted);
    }

    [Fact]
    public void ArcPress_JumpsToTheFinger_AndADragSendsOnlyChangedValues()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive(volume: 1000);

        pod.PressArc(50);
        pod.NowMs += 100; // enough slew budget for the whole move
        var (x, y) = PanelGeometry.ArcPoint(60);
        pod.Touch(x, y, true);
        pod.Touch(x, y, true); // same point: no new value
        pod.ReleaseAt(x, y);

        Assert.Equal(["ChangeStart", "VolumeChanged Volume=5000", "VolumeChanged Volume=6000", "ChangeEnd"], pod.TakeSent());
        Assert.Equal(60, pod.Screen.VolumePercent);
    }

    [Fact]
    public void ArcPress_DeepInTheDeadGap_IsRefused_AndNearAnEnd_Clamps()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();

        var bottom = PanelGeometry.SweepPoint(315); // the middle of the gap
        pod.Tap(bottom.X, bottom.Y);
        Assert.Empty(pod.TakeSent());

        var nearMax = PanelGeometry.SweepPoint(275); // 5 degrees past the end, inside the 12 degree tolerance
        pod.Tap(nearMax.X, nearMax.Y);
        Assert.Equal(["ChangeStart", "VolumeChanged Volume=10000", "ChangeEnd"], pod.TakeSent());
    }

    [Fact]
    public void Confirmation_ArrivingWhileTheFingerIsDown_IsHeldUntilRelease()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive(volume: 2000);
        pod.PressArc(70);

        pod.Receive(new StateSync { Volume = 3000, Flags = Live }); // mid-bracket: Core 0 keeps only the flags
        Assert.Equal(70, pod.Screen.VolumePercent);
        Assert.Equal(2000, pod.Mirror.Volume);

        var (x, y) = PanelGeometry.ArcPoint(70);
        pod.ReleaseAt(x, y);
        pod.Receive(new StateSync { Volume = 7000, Flags = Live });
        Assert.Equal(70, pod.Screen.VolumePercent);
        Assert.Equal(7000, pod.Mirror.Volume);
    }

    [Fact]
    public void MuteArrivingDuringAVolumeDrag_IsShownAtOnce_TheVolumeStaysUnderTheFinger()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive(volume: 2000, muted: false);
        pod.PressArc(70);
        Assert.Equal("ChangeStart", pod.TakeSent()[0]);

        pod.Receive(new StateSync { Volume = 3000, Muted = 1, Flags = Live }); // a mute made elsewhere, mid-drag
        Assert.True(pod.Screen.Muted);
        Assert.True(pod.Mirror.Muted);
        Assert.Equal(70, pod.Screen.VolumePercent); // the bracket's own field is dropped
        Assert.Equal(2000, pod.Mirror.Volume);
        Assert.Equal(PodSyncState.Confirmed, pod.Mirror.SyncState); // not a confirmation of the gesture

        var (x, y) = PanelGeometry.ArcPoint(70);
        pod.ReleaseAt(x, y);
        Assert.Equal(PodSyncState.Pending, pod.Mirror.SyncState);
        pod.Receive(new StateSync { Volume = 7000, Muted = 1, Flags = Live });
        Assert.Equal(PodSyncState.Confirmed, pod.Mirror.SyncState);
        Assert.True(pod.Screen.Muted);
    }

    [Fact]
    public void AvailabilityLostMidGesture_ClosesTheBracket_AndSwallowsTheRest()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.PressArc(30);
        pod.TakeSent();

        pod.Receive(new StateSync { Volume = 5000, Flags = StateSyncFlags.Paired }); // endpoint gone
        Assert.Equal(["ChangeEnd"], pod.TakeSent());
        Assert.Equal(ScreenView.NoEndpoint, pod.Screen.View);

        // The finger was still down: whatever Core 1 still sends of that gesture is swallowed.
        var (x, y) = PanelGeometry.ArcPoint(30);
        pod.ReleaseAt(x, y);
        Assert.Empty(pod.TakeSent());
    }

    [Fact]
    public void HandshakeRequestMidBracket_ClosesItSilently_AndStartsAFreshSession()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.PressArc(30);
        pod.TakeSent();

        pod.Receive(new HandshakeRequest());
        Assert.Equal(["Handshake ProtocolVersion=7 FirmwareVersion=0.8.0 BuildType=DevRelease"], pod.TakeSent()); // no ChangeEnd
        Assert.False(pod.Mirror.FlagsKnown);

        var (x, y) = PanelGeometry.ArcPoint(30);
        pod.ReleaseAt(x, y);
        Assert.Empty(pod.TakeSent());
    }

    [Fact]
    public void NoResyncAfterChangeEnd_AsksDirectly_ThenGoesUnanswered()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.TapMute();
        pod.TakeSent();

        pod.Advance(399);
        Assert.Empty(pod.TakeSent());
        pod.Advance(1); // the grace, counted from the ChangeEnd's delivery
        Assert.Equal(["ResyncRequest"], pod.TakeSent());
        Assert.Equal(ResyncPhase.WaitAnswer, pod.Diag.ResyncPhase);

        pod.Advance(400);
        Assert.Equal(["ResyncRequest"], pod.TakeSent()); // the second request, fired on entry
        Assert.Equal(PodSyncState.Unanswered, pod.Mirror.SyncState);
        Assert.Equal(ScreenView.Unanswered, pod.Screen.View);

        pod.TapMute(); // a touch on the status view asks again
        Assert.Equal(["ResyncRequest"], pod.TakeSent());

        pod.Receive(new StateSync { Volume = 5000, Flags = Live });
        Assert.Equal(ScreenView.Controls, pod.Screen.View);
    }

    [Fact]
    public void UndeliveredChangeEnd_WaitsTheLongTimeout()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.Ready = false; // the ChangeEnd cannot be queued
        pod.Firmware.Intents.TryPush(new IntentEvent(IntentKind.ChangeStart));
        pod.Firmware.Intents.TryPush(new IntentEvent(IntentKind.ChangeEnd));
        pod.Run();
        pod.Ready = true;

        pod.Advance(1999);
        Assert.Empty(pod.TakeSent());
        pod.Advance(1);
        Assert.Equal(["ResyncRequest"], pod.TakeSent());
    }

    [Fact]
    public void AFrameNobodyReads_MeansServiceIsGone()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.HostReading = false;
        pod.TapMute();

        pod.Advance(999);
        Assert.Equal(PodLinkState.Active, pod.Mirror.LinkState);
        pod.Advance(1);
        Assert.Equal(PodLinkState.ServiceUnavailable, pod.Mirror.LinkState);
        Assert.Equal(ScreenView.NoService, pod.Screen.View);
    }

    [Fact]
    public void TheStalledFrameReadLate_AsksOnceForAFreshSession()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.HostReading = false;
        pod.TapMute();
        pod.Advance(1000);
        Assert.Equal(PodLinkState.ServiceUnavailable, pod.Mirror.LinkState);
        pod.TakeSent();

        // A tap while the frame is still stuck is the automatic path's job: it adds nothing (docs/pod/02-usb-transport.md §2.7).
        pod.TapMute();
        pod.HostReading = true;
        pod.Run();

        var sent = pod.TakeSent();
        Assert.Equal("ReconnectRequest", sent[^1]);
        Assert.Single(sent, s => s == "ReconnectRequest");
        Assert.Equal(PodLinkState.ServiceUnavailable, pod.Mirror.LinkState); // only a HandshakeRequest leaves it
    }

    [Fact]
    public void ATapInNoService_AsksOnlyWithNothingInFlight_AndAnUnreadRequestBlocksTheNext()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.HostReading = false;
        pod.TapMute();
        pod.Advance(1000);
        pod.HostReading = true;
        pod.Run();
        pod.TakeSent(); // the stale frame and the automatic request

        pod.HostReading = false;
        pod.TapMute(); // nothing in flight: asks
        pod.TapMute(); // its own request is unread: nothing
        pod.HostReading = true;
        pod.Run();

        Assert.Equal(["ReconnectRequest"], pod.TakeSent());
    }

    [Fact]
    public void Injection_ReplaysAsABracket_OnlyOnADevBuildAndWhileControllable()
    {
        var dev = new FirmwareHarness();
        dev.BecomeLive(volume: 1000);
        dev.Receive(new SetVolume { Volume = 4200 });
        Assert.Equal(["ChangeStart", "VolumeChanged Volume=4200", "ChangeEnd"], dev.TakeSent());
        Assert.Equal(10, dev.Screen.VolumePercent); // the widget does not move until Service confirms

        var orphan = new FirmwareHarness();
        orphan.BecomeLive(flags: StateSyncFlags.None);
        orphan.Receive(new SetMute { Muted = 1 });
        Assert.Empty(orphan.TakeSent());

        var release = new FirmwareHarness(PodBuildType.Release);
        release.BecomeLive();
        release.Receive(new SetVolume { Volume = 4200 });
        Assert.Empty(release.TakeSent());
    }

    [Fact]
    public void EnterLoader_ShowsTheUpdatingScreen_AcksOnceItIsUp_AndRebootsAfterDelivery()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.HostReading = false;

        pod.Receive(new EnterLoader());
        Assert.Equal(ScreenView.Updating, pod.Screen.View);
        Assert.Equal(["EnterLoaderAck"], pod.TakeSent());
        Assert.False(pod.RebootedToLoader); // the ack is still in flight

        pod.HostReading = true;
        pod.Run();
        Assert.True(pod.RebootedToLoader);

        pod.Receive(new HandshakeRequest()); // nothing brings the link back under the updating screen
        Assert.Empty(pod.TakeSent());
    }

    [Fact]
    public void TxQueueFull_HoldsIntentsInTheRing_DroppingNone()
    {
        // docs/pod/03-multicore.md §3.5: Core 0 takes an intent only while the TX queue has a slot, so a burst waits.
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.HostReading = false;

        for (var i = 0; i < 20; i++)
        {
            pod.Firmware.Intents.TryPush(new IntentEvent(IntentKind.ChangeStart));
            pod.Run();
        }

        Assert.Equal(16, pod.Diag.TxPending);
        Assert.Equal(0u, pod.Diag.TxDropped);
        Assert.Equal(4, pod.Firmware.Intents.Used);

        pod.HostReading = true;
        pod.Run();
        Assert.Equal(0, pod.Firmware.Intents.Used);
        Assert.Equal(20, pod.TakeSent().Count);
    }

    [Fact]
    public void TxQueueFull_DropsTheNewestCore0Frame()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.HostReading = false;
        for (var i = 0; i < 16; i++)
        {
            pod.Firmware.Intents.TryPush(new IntentEvent(IntentKind.ChangeStart));
            pod.Run();
        }

        pod.Receive(new StateSync { Volume = 5000, Flags = StateSyncFlags.Paired }); // availability lost mid-bracket: Core 0's own ChangeEnd finds the queue full

        Assert.Equal(16, pod.Diag.TxPending);
        Assert.Equal(1u, pod.Diag.TxDropped);
    }

    [Fact]
    public void ServiceStoppingAndHandshakeRejected_SetTheLink()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.Receive(new ServiceStopping());
        Assert.Equal(PodLinkState.WaitingHandshake, pod.Mirror.LinkState);

        pod.Receive(new HandshakeRequest());
        pod.Receive(new HandshakeRejected { ExpectedProtocolVersion = 7 });
        Assert.Equal(ScreenView.BadFirmware, pod.Screen.View); // equal cannot be a version verdict: the firmware default
    }

    [Theory]
    [InlineData(8, ScreenView.BadFirmware, false)] // Service is newer: update the Pod
    [InlineData(6, ScreenView.OutdatedPc, true)]   // Service is older (a 0.x PC): update the PC software
    public void HandshakeRejected_BlamesTheSideThatIsBehind(ushort expected, ScreenView view, bool pcOutdated)
    {
        var pod = new FirmwareHarness();
        pod.Receive(new HandshakeRequest());
        pod.Receive(new HandshakeRejected { ExpectedProtocolVersion = expected });

        Assert.Equal(PodLinkState.Rejected, pod.Mirror.LinkState);
        Assert.Equal(pcOutdated, pod.Mirror.PcOutdated);
        Assert.Equal(view, pod.Screen.View);

        pod.Receive(new HandshakeRequest()); // a fresh session forgets the verdict
        Assert.False(pod.Mirror.PcOutdated);
        Assert.Equal(ScreenView.Connecting, pod.Screen.View);
    }

    [Fact]
    public void AudioNameAndPodName_ReachTheScreen_AndClearAtASessionBoundary()
    {
        var pod = new FirmwareHarness();
        pod.Receive(new HandshakeRequest());
        pod.Receive(new PodName { Name = PodNameText.FromString("Desk") });
        pod.Receive(new AudioName { Flow = AudioNameFlow.Render, Alias = AudioAlias.FromString("Speakers") });
        Assert.Equal("Desk", pod.Screen.NameLabel);
        Assert.Equal("speaker", pod.Screen.Glyph);
        Assert.Equal("Speakers", pod.Screen.Alias);

        pod.Receive(new HandshakeRequest());
        Assert.Equal("Auris Pod", pod.Screen.NameLabel);
        Assert.Equal("mic", pod.Screen.Glyph);
    }

    [Fact]
    public void JunkInATransfer_DropsTheRest_ButKeepsWhatCameBefore()
    {
        var pod = new FirmwareHarness();
        pod.ReceiveRaw(0x01, 0x7E, 0x01); // HandshakeRequest, then an unknown id
        Assert.Single(pod.TakeSent());
        Assert.Equal(1u, pod.Diag.RxCount);
    }

    [Fact]
    public void BusSuspend_GoesDark_IgnoresTouch_AndResumeKeepsTheSession()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.TakeSent();
        pod.Firmware.ControlLink.OnSuspend();
        pod.Run();
        Assert.True(pod.Screen.Dark);

        pod.TapMute();
        Assert.True(pod.Screen.Dark);
        Assert.Empty(pod.TakeSent());

        pod.Firmware.ControlLink.OnResume();
        pod.Run();
        Assert.False(pod.Screen.Dark);
        Assert.Equal(ScreenView.Controls, pod.Screen.View);
        Assert.False(pod.Screen.Muted);

        pod.Firmware.ControlLink.OnMount(); // a re-enumeration ends the session
        pod.Run();
        Assert.Equal(PodLinkState.WaitingHandshake, pod.Mirror.LinkState);
    }

    [Fact]
    public void BusSuspend_WithAFingerDown_ReleasesItOnWake_AndSendsNothingOfIt()
    {
        var pod = new FirmwareHarness();
        pod.BecomeLive();
        pod.PressArc(50);
        Assert.True(pod.Screen.ArcPressed);
        pod.TakeSent();

        pod.Firmware.ControlLink.OnSuspend();
        pod.Run();
        pod.Firmware.ControlLink.OnResume();
        pod.Run();

        Assert.False(pod.Screen.Dark);
        Assert.False(pod.Screen.ArcPressed);
        Assert.Empty(pod.TakeSent()); // the bracket was abandoned at the suspend; its ChangeEnd is swallowed
    }
}
