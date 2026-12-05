using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod.Firmware.Core1;

/// <summary>
/// src/Auris.Pod/src/ui/main_screen.c's logic without LVGL: the circular hit areas, the mute tap and its
/// tap-versus-drag threshold, the arc's jump-to-finger with the dead gap (docs/pod/05-touch-interaction.md §5.2), the
/// downward pull into the settings panel, the status view's touch-to-resync (docs/pod/02-usb-transport.md §2.8), the
/// touch lock's hold-then-act rule (docs/pod/05-touch-interaction.md §5.5), the view decision and the
/// adopt-on-new-confirmation rule. Animations are not emulated: where the firmware arms a locked control at the end of an
/// animation, this arms it at the first touch sample at or past the hold time. Core 1 only.
/// </summary>
public sealed class MainScreen(PodSettings settings, InputTunables input, SettingsPanel panel, EventRing<IntentEvent> intents, IPodTrace trace)
{
    private enum Target
    {
        None,
        Mute,
        Arc,
        Status,
        Panel,
    }

    /// <summary><c>hold_t</c>: a locked control's progress through one press.</summary>
    private enum Hold
    {
        Off,
        Waiting,
        Armed,
        Dropped,
    }

    private ScreenView _view = ScreenView.NoService;
    private bool _viewValid;
    private bool _controllable;
    private uint _adoptedSeq;
    private uint _adoptedVolumeSeq;
    private uint _adoptedMutedSeq;

    private Target _pressTarget;
    private bool _pressMoved;
    private bool _pulling;
    private (int X, int Y) _pressOrigin;
    private long _pressTimeMs;
    private bool _arcBracket;
    private bool _arcMinClose = true;
    private double _arcLastAngle;
    private long _arcLastMs;
    private Hold _muteHold;
    private Hold _arcHold;
    private int _holdMs;

    public ScreenView View => _view;

    /// <summary>The arc is drawn thicker: a locked press has reached its hold time (<c>arc_hold_armed</c>).</summary>
    public bool ArcArmed => _pressTarget == Target.Arc && _arcHold == Hold.Armed;

    /// <summary>The mute's hold ring is filling: a locked press waiting for its hold time.</summary>
    public bool MuteHoldPending => _pressTarget == Target.Mute && _muteHold == Hold.Waiting;

    /// <summary>Displayed values: provisional after a gesture until a confirmation is adopted.</summary>
    public int VolumePercent { get; private set; }

    public bool Muted { get; private set; }

    public AudioNameFlow Flow { get; private set; } = AudioNameFlow.Capture;

    public string PodName { get; private set; } = "";

    public string Alias { get; private set; } = "";

    /// <summary>The disc shows its pressed pose: at once when unlocked, from the hold time when locked.</summary>
    public bool MutePressed => _pressTarget == Target.Mute && !_pressMoved && (_muteHold is Hold.Off or Hold.Armed);

    public bool ArcPressed => _pressTarget == Target.Arc;

    public bool AdoptionHeld { get; private set; }

    /// <summary>GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8): main_screen.c's gesture_probe_t.</summary>
    public GestureProbe Probe { get; } = new();

    // ---------------------------------------------------------------- touch

    /// <summary>One sample from the touch queue, in panel coordinates after rotation.</summary>
    public void OnTouch(TouchSample sample)
    {
        if (sample.Pressed && _pressTarget == Target.None)
        {
            Press(sample);
        }
        else if (sample.Pressed)
        {
            Pressing(sample);
        }
        else if (_pressTarget != Target.None)
        {
            Release(sample);
        }
    }

    private void Press(TouchSample s)
    {
        _pressOrigin = (s.X, s.Y);
        _pressTimeMs = s.TimeMs;
        _pressMoved = false;
        _pulling = false;
        _muteHold = Hold.Off;
        _arcHold = Hold.Off;
        _holdMs = 0;

        if (panel.Covering)
        {
            _pressTarget = Target.Panel;
            return;
        }

        if (_view != ScreenView.Controls)
        {
            _pressTarget = Target.Status;
            return;
        }

        var dx = s.X - PanelGeometry.Center;
        var dy = s.Y - PanelGeometry.Center;
        var inMuteCircle = (dx * dx) + (dy * dy) <= PanelGeometry.TouchR * PanelGeometry.TouchR;
        if (inMuteCircle)
        {
            _pressTarget = Target.Mute;
            Probe.MutePresses++;
            if (settings.MuteHoldInForceMs > 0)
            {
                // Locked: the toggle waits for the hold (mute_hold_begin). With nothing to control yet, the press can
                // never toggle, even if the Pod becomes controllable before release.
                _holdMs = settings.MuteHoldInForceMs;
                _muteHold = _controllable ? Hold.Waiting : Hold.Dropped;
            }

            return;
        }

        _pressTarget = Target.Arc;
        _arcBracket = false;
        Probe.ArcPresses++;
        if (settings.SliderHoldInForceMs > 0)
        {
            ArcHoldPress(s, settings.SliderHoldInForceMs);
            return;
        }

        // A ring too full to open the bracket refuses the press, checked before the arc jumps so it moves nothing.
        if (!_controllable || !IntentRingHasRoom(2) || !ArcJumpToPoint(s))
        {
            if (!_controllable) Probe.ArcUncontrollable++;
            else if (!IntentRingHasRoom(2)) Probe.ArcRingFull++;
            else Probe.ArcDeadGap++;
            trace.Write(TraceSource.Core1, "arc-refused", !_controllable ? "not controllable" : !IntentRingHasRoom(2) ? "intent ring full" : "press in the dead gap");
            return;
        }

        Probe.ArcBegun++;
        _arcBracket = true;
        Emit(IntentKind.ChangeStart, (ushort)BracketKind.Volume);
        Emit(IntentKind.VolumeDelta, (ushort)(VolumePercent * PanelGeometry.BpPerPercent));
    }

    private void Pressing(TouchSample s)
    {
        switch (_pressTarget)
        {
            // The settings are held off while a transfer runs: no pull.
            case Target.Status when _view == ScreenView.Configuring:
                break;

            case Target.Mute or Target.Status:
                if (_pressMoved)
                {
                    PullTrack(s, firstMove: false);
                    break;
                }

                ArmMuteIfDue(s.TimeMs);
                var dx = s.X - _pressOrigin.X;
                var dy = s.Y - _pressOrigin.Y;
                var limit = input.MoveCancelPx;
                if ((dx * dx) + (dy * dy) > limit * limit)
                {
                    _pressMoved = true;
                    // Moving past the tap limit gives the press to the pull, armed or not (mute_hold_cancel).
                    if (_muteHold == Hold.Waiting)
                    {
                        _muteHold = Hold.Dropped;
                    }

                    PullTrack(s, firstMove: true);
                    if (_pressTarget == Target.Mute)
                    {
                        Probe.MuteMoved++;
                        if (_pulling) Probe.MutePulls++;
                    }
                }

                break;

            case Target.Arc when _arcBracket:
                ArcDrag(s);
                break;

            case Target.Arc when _arcHold is Hold.Waiting or Hold.Armed:
                ArcHoldPressing(s);
                break;

            case Target.Panel:
                // A drag up moves the open panel away (docs/pod/04-display-rendering.md §4.11); nothing scrolls with
                // today's buttons, so there is no list to scroll first. A page closes on a sideways swipe.
                var pdx = s.X - _pressOrigin.X;
                var pdy = s.Y - _pressOrigin.Y;
                if (!_pressMoved && (pdx * pdx) + (pdy * pdy) > input.MoveCancelPx * input.MoveCancelPx)
                {
                    _pressMoved = true;
                    if (panel.State == PanelState.Page && Math.Abs(pdx) > Math.Abs(pdy))
                    {
                        panel.ClosePage();
                    }
                    else if (panel.State == PanelState.Open && pdy < 0 && -pdy >= Math.Abs(pdx))
                    {
                        panel.Close("swiped up");
                    }
                }

                break;
        }
    }

    private void Release(TouchSample s)
    {
        var target = _pressTarget;
        _pressTarget = Target.None;

        switch (target)
        {
            case Target.Mute:
                if (_pressMoved)
                {
                    PullRelease(s);
                    break;
                }

                ArmMuteIfDue(s.TimeMs);
                if (_muteHold == Hold.Waiting)
                {
                    // Let go before the hold time: nothing is shown, nothing is sent.
                    Probe.MuteHoldShort++;
                    trace.Write(TraceSource.Core1, "touch-lock", "mute released before the hold time");
                    break;
                }

                if (_muteHold == Hold.Dropped)
                {
                    Probe.MuteUncontrollable++;
                    break;
                }

                if (!_controllable)
                {
                    Probe.MuteUncontrollable++;
                    break;
                }

                // A ring too full to take the bracket refuses the tap like an uncontrollable Pod does.
                if (!Emit(IntentKind.ChangeStart, (ushort)BracketKind.Mute))
                {
                    Probe.MuteRingFull++;
                    break;
                }

                Probe.MuteBegun++;
                Muted = !Muted;
                Emit(IntentKind.MuteDelta, Muted ? (ushort)1 : (ushort)0);
                Emit(IntentKind.ChangeEnd);
                break;

            case Target.Status:
                if (PullRelease(s) || _pressMoved)
                {
                    break;
                }

                if (_view == ScreenView.Unanswered)
                {
                    Emit(IntentKind.ResyncRequest);
                }
                else if (_view == ScreenView.NoService)
                {
                    Emit(IntentKind.ReconnectRequest);
                }

                break;

            case Target.Arc:
                if (_arcBracket)
                {
                    Emit(IntentKind.ChangeEnd);
                    _arcBracket = false;
                }

                break;
        }
    }

    private void ArmMuteIfDue(long nowMs)
    {
        if (_muteHold == Hold.Waiting && nowMs - _pressTimeMs >= _holdMs)
        {
            _muteHold = Hold.Armed;
        }
    }

    /// <summary><c>arc_hold_press</c>: refused like an unlocked press, judged where the finger landed; otherwise waits.</summary>
    private void ArcHoldPress(TouchSample s, int holdMs)
    {
        if (!_controllable || !ArcPointAngle(s, out _))
        {
            if (!_controllable) Probe.ArcUncontrollable++;
            else Probe.ArcDeadGap++;
            trace.Write(TraceSource.Core1, "arc-refused", !_controllable ? "not controllable" : "press in the dead gap");
            _arcHold = Hold.Dropped;
            return;
        }

        _holdMs = holdMs;
        _arcHold = Hold.Waiting;
    }

    /// <summary>
    /// <c>arc_hold_pressing</c>: moving before the hold time drops the press; the first movement after it jumps the volume
    /// to the finger and opens the bracket (<c>arc_hold_begin_drag</c>).
    /// </summary>
    private void ArcHoldPressing(TouchSample s)
    {
        if (_arcHold == Hold.Waiting && s.TimeMs - _pressTimeMs >= _holdMs)
        {
            _arcHold = Hold.Armed;
        }

        var dx = s.X - _pressOrigin.X;
        var dy = s.Y - _pressOrigin.Y;
        var limit = input.MoveCancelPx;
        if ((dx * dx) + (dy * dy) <= limit * limit)
        {
            return;
        }

        if (_arcHold == Hold.Waiting)
        {
            Probe.ArcHoldDropped++;
            trace.Write(TraceSource.Core1, "touch-lock", "arc moved before the hold time");
            _arcHold = Hold.Dropped;
            return;
        }

        if (!_controllable || !IntentRingHasRoom(2))
        {
            if (!_controllable) Probe.ArcUncontrollable++;
            else Probe.ArcRingFull++;
            _arcHold = Hold.Dropped;
            return;
        }

        if (!ArcJumpToPoint(s))
        {
            return; // in the dead gap: still armed, for the next movement
        }

        Probe.ArcBegun++;
        _arcBracket = true;
        Emit(IntentKind.ChangeStart, (ushort)BracketKind.Volume);
        Emit(IntentKind.VolumeDelta, (ushort)(VolumePercent * PanelGeometry.BpPerPercent));
    }

    private void PullTrack(TouchSample s, bool firstMove)
    {
        var dx = s.X - _pressOrigin.X;
        var dy = s.Y - _pressOrigin.Y;
        if (firstMove)
        {
            if (dy > 0 && dy >= Math.Abs(dx))
            {
                _pulling = true;
                panel.PullBegin(dy, _pressTimeMs, s.TimeMs);
            }

            return;
        }

        if (_pulling)
        {
            panel.PullMove(dy, s.TimeMs);
        }
    }

    /// <summary>The release carries the lift point, which after a slow frame is part of the flick.</summary>
    private bool PullRelease(TouchSample s)
    {
        if (!_pulling)
        {
            return false;
        }

        PullTrack(s, firstMove: false);
        _pulling = false;
        panel.PullEnd();
        return true;
    }

    /// <summary>The finger's angle into the sweep, 0 at the start; values past the sweep are in the dead gap.</summary>
    private static double SweepAngle(TouchSample s)
    {
        var angle = (Math.Atan2(s.Y - PanelGeometry.Center, s.X - PanelGeometry.Center) * 180 / Math.PI) - PanelGeometry.ArcRotation;
        while (angle < 0)
        {
            angle += 360;
        }

        return angle % 360;
    }

    /// <summary><c>arc_jump_to_point</c>: near either end of the dead gap clamps to that end, deeper in is refused.</summary>
    private bool ArcJumpToPoint(TouchSample s)
    {
        if (!ArcPointAngle(s, out var angle))
        {
            return false;
        }

        SetArcAngle(angle, s.TimeMs);
        return true;
    }

    /// <summary><c>arc_point_value</c>: the angle the finger means, or false in the dead gap.</summary>
    private bool ArcPointAngle(TouchSample s, out double angle)
    {
        angle = 0;
        if (s.X == PanelGeometry.Center && s.Y == PanelGeometry.Center)
        {
            return false;
        }

        angle = SweepAngle(s);
        if (angle > PanelGeometry.ArcRangeDeg)
        {
            var tolerance = input.ArcGapToleranceDeg;
            if (angle - PanelGeometry.ArcRangeDeg <= tolerance)
            {
                angle = PanelGeometry.ArcRangeDeg;
            }
            else if (360 - angle <= tolerance)
            {
                angle = 0;
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// lv_arc's own drag tracking, approximated: the knob follows the finger at no more than <c>arc_change_rate</c> degrees
    /// per second, and a finger crossing the dead gap pins the knob to the end it was nearer (lv_arc's <c>min_close</c>).
    /// </summary>
    private void ArcDrag(TouchSample s)
    {
        var angle = SweepAngle(s);
        if (angle > PanelGeometry.ArcRangeDeg)
        {
            angle = _arcMinClose ? 0 : PanelGeometry.ArcRangeDeg;
        }

        var maxStep = input.ArcChangeRate * Math.Max(0, s.TimeMs - _arcLastMs) / 1000.0;
        var delta = Math.Clamp(angle - _arcLastAngle, -maxStep, maxStep);
        var previous = VolumePercent;
        SetArcAngle(_arcLastAngle + delta, s.TimeMs);
        if (VolumePercent != previous && !Emit(IntentKind.VolumeDelta, (ushort)(VolumePercent * PanelGeometry.BpPerPercent)))
        {
            Probe.DeltasRefused++;
        }
    }

    private void SetArcAngle(double angle, long timeMs)
    {
        _arcLastAngle = angle;
        _arcLastMs = timeMs;
        _arcMinClose = angle < PanelGeometry.ArcRangeDeg / 2.0;
        // lv_map: integer mapping of the angle onto 0..ARC_MAX.
        VolumePercent = (int)((int)angle * PanelGeometry.ArcMax / PanelGeometry.ArcRangeDeg);
    }

    /// <summary>
    /// <c>pod_intent_ring_has_room</c>: whether <paramref name="pushes"/> intents that are not a ChangeEnd fit while one
    /// slot stays free for the ChangeEnd of whatever bracket is open (docs/pod/03-multicore.md §3.5).
    /// </summary>
    public bool IntentRingHasRoom(int pushes) => intents.Free >= pushes + 1;

    /// <summary>
    /// <c>emit</c>: a ChangeEnd is always pushed; every other kind leaves a slot for it, and a ChangeStart also needs room
    /// for the value after it. Returns whether the intent was accepted.
    /// </summary>
    private bool Emit(IntentKind kind, ushort value = 0)
    {
        if (kind != IntentKind.ChangeEnd && !IntentRingHasRoom(kind == IntentKind.ChangeStart ? 2 : 1))
        {
            trace.Write(TraceSource.Core1, "ring-full", $"intent ring refused {kind}");
            return false;
        }

        return intents.TryPush(new IntentEvent(kind, value));
    }

    /// <summary>
    /// GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8): what became of every press on the controls.
    /// The press-lost counts stay zero here: the emulated touch queue has no LVGL PRESS_LOST.
    /// </summary>
    public sealed class GestureProbe
    {
        public int ArcPresses;
        public int ArcBegun;
        public int ArcUncontrollable;
        public int ArcRingFull;
        public int ArcDeadGap;
        public int ArcHoldDropped;
        public int ArcPressLost;
        public int DeltasRefused;
        public int MutePresses;
        public int MuteBegun;
        public int MuteMoved;
        public int MutePulls;
        public int MuteHoldShort;
        public int MutePressLost;
        public int MuteUncontrollable;
        public int MuteRingFull;

        public void Reset()
        {
            ArcPresses = ArcBegun = ArcUncontrollable = ArcRingFull = ArcDeadGap = ArcHoldDropped = ArcPressLost = DeltasRefused = 0;
            MutePresses = MuteBegun = MuteMoved = MutePulls = MuteHoldShort = MutePressLost = MuteUncontrollable = MuteRingFull = 0;
        }
    }

    // ---------------------------------------------------------------- state

    /// <summary><c>decide_view</c>: order is priority.</summary>
    public static ScreenView DecideView(RenderState s)
    {
        // A suspended bus never reaches here: the Pod is dark until the resume (Core1Loop.StayDark).
        switch (s.LinkState)
        {
            case PodLinkState.WaitingHandshake or PodLinkState.ServiceUnavailable:
                return ScreenView.NoService;
            case PodLinkState.Rejected:
                return s.PcOutdated ? ScreenView.OutdatedPc : ScreenView.BadFirmware;
            case PodLinkState.Updating:
                return ScreenView.Updating;
        }

        if (s.TransferBusy)
        {
            return ScreenView.Configuring;
        }

        if (s.SyncState == PodSyncState.Unanswered)
        {
            return ScreenView.Unanswered;
        }

        if (!s.FlagsKnown)
        {
            return ScreenView.Connecting;
        }

        if ((s.Flags & StateSyncFlags.Paired) == 0)
        {
            return ScreenView.NoPairing;
        }

        return (s.Flags & StateSyncFlags.AudioAvailable) == 0 ? ScreenView.NoEndpoint : ScreenView.Controls;
    }

    /// <summary><c>main_screen_apply_state</c>.</summary>
    public void ApplyState(RenderState snapshot)
    {
        _controllable = snapshot.Controllable;
        Flow = snapshot.AudioIdentityKnown ? snapshot.AudioFlow : AudioNameFlow.Capture;
        PodName = snapshot.PodName;
        Alias = snapshot.AudioAlias;

        var view = DecideView(snapshot);
        if (view != _view || !_viewValid)
        {
            if (view != _view)
            {
                trace.Write(TraceSource.Core1, "view", $"{_view} -> {view}");
            }

            if (view == ScreenView.Configuring)
            {
                // lv_port_cancel_press: the press in progress ends with no release, and the panel goes at once.
                _pressTarget = Target.None;
                _pressMoved = false;
                _pulling = false;
                _arcBracket = false;
                _muteHold = Hold.Off;
                _arcHold = Hold.Off;
                panel.Close("transfer");
            }

            _view = view;
            _viewValid = true;
        }

        if (view != ScreenView.Controls)
        {
            AdoptionHeld = false;
            return;
        }

        // The field a mid-bracket sync kept (docs/pod/02-usb-transport.md §2.7): taken at once unless a finger is on that control.
        if (snapshot.MutedSeq != _adoptedMutedSeq && _pressTarget != Target.Mute)
        {
            _adoptedMutedSeq = snapshot.MutedSeq;
            Muted = snapshot.Muted;
        }

        if (snapshot.VolumeSeq != _adoptedVolumeSeq && _pressTarget != Target.Arc)
        {
            _adoptedVolumeSeq = snapshot.VolumeSeq;
            VolumePercent = snapshot.Volume / PanelGeometry.BpPerPercent;
        }

        if (snapshot.ConfirmSeq == _adoptedSeq)
        {
            AdoptionHeld = false;
            return;
        }

        // A finger is down: hold the adoption rather than consume it.
        if (_pressTarget is Target.Mute or Target.Arc)
        {
            AdoptionHeld = true;
            return;
        }

        AdoptionHeld = false;
        _adoptedSeq = snapshot.ConfirmSeq;
        VolumePercent = snapshot.Volume / PanelGeometry.BpPerPercent;
        Muted = snapshot.Muted;
    }
}
