using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod.Firmware.Core1;

/// <summary>
/// src/Auris.Pod/src/ui/settings_panel.c's behaviour without its drawing (docs/pod/04-display-rendering.md §4.11): the
/// pull that opens it with the shared release rule, the buttons and pages, live-applied settings, and the one commit
/// when it settles hidden. Inside the open panel the emulator takes semantic actions (a button, a slider value, a
/// swipe) instead of hit-testing the button layout; the settle animations are instant. Core 1 only.
/// The Dev Tools hub is ported as navigation (its pages open over it and close back to it) and for what its controls ask
/// of Core 0 (<see cref="DiagControl"/>); the pages' contents are drawing only.
/// </summary>
public sealed class SettingsPanel(PodSettings settings, InputTunables input, bool devTools, DiagControl diag, IPodTrace trace)
{
    /// <summary><c>s_timeout_steps_s</c>: "never" sits at the far right.</summary>
    public static readonly IReadOnlyList<int> IdleTimeoutSteps = [10, 15, 30, 60, 120, 300, 600, 0];

    private int _pullDy;
    private long _pullStartMs;
    private (int Dy, long T) _previous;
    private (int Dy, long T) _last;

    public PanelState State { get; private set; }

    public PanelPage Page { get; private set; }

    /// <summary><c>s_frozen</c>: the Dev Tools pages hold one moment. Kept across pages, as on the Pod.</summary>
    public bool Frozen { get; private set; }

    public int OffsetPercent => State switch
    {
        PanelState.Following => Math.Clamp(_pullDy * 100 / PanelGeometry.Size, 0, 100),
        PanelState.Open or PanelState.Page => 100,
        _ => 0,
    };

    public IReadOnlyList<string> Buttons => devTools
        ? ["display", "touch-lock", "rotate", "language", "info", "dev"]
        : ["display", "touch-lock", "rotate", "language", "info"];
    /// <summary>Whether the panel owns the touch: anywhere but hidden, it covers the main screen.</summary>
    public bool Covering => State != PanelState.Hidden;

    // ---------------------------------------------------------------- the pull, handed over by the main screen

    public void PullBegin(int dy, long pressMs, long nowMs)
    {
        State = PanelState.Following;
        _pullDy = Math.Max(0, dy);
        _pullStartMs = pressMs;
        _previous = (0, pressMs);
        _last = (_pullDy, nowMs);
    }

    public void PullMove(int dy, long nowMs)
    {
        _previous = _last;
        _pullDy = Math.Clamp(dy, 0, PanelGeometry.Size);
        _last = (_pullDy, nowMs);
    }

    public void PullEnd()
    {
        if (SlideRelease(_pullDy, PanelGeometry.Size, Velocity()))
        {
            State = PanelState.Open;
            trace.Write(TraceSource.Core1, "panel", "opened");
        }
        else
        {
            SettleHidden("pull released short");
        }
    }

    /// <summary>
    /// <c>slide_release</c>: a flick faster than the fling speed decides by direction alone; any clear movement (faster
    /// than an eighth of it) decides by direction; a finger held still decides by position against the commit share.
    /// </summary>
    private bool SlideRelease(int travelled, int full, double velocityPxS)
    {
        // A fling and a clear movement both decide by direction, so one test covers the two rules.
        if (Math.Abs(velocityPxS) > input.SlideFlingPxS / 8.0)
        {
            return velocityPxS > 0;
        }

        return travelled * 100 >= full * input.SlideCommitPct;
    }

    private double Velocity()
    {
        var (from, to) = _last.T > _previous.T ? (_previous, _last) : ((0, _pullStartMs), _last);
        var dt = to.Item2 - from.Item2;
        return dt <= 0 ? 0 : (to.Item1 - from.Item1) * 1000.0 / dt;
    }

    // ---------------------------------------------------------------- inside the open panel

    /// <summary>A drag up moves the panel away: the same release rule, travelled upward.</summary>
    public void Close(string why)
    {
        if (State == PanelState.Hidden)
        {
            return;
        }

        SettleHidden(why);
    }

    public bool PressButton(string button)
    {
        if (State != PanelState.Open || !Buttons.Contains(button))
        {
            return false;
        }

        switch (button)
        {
            case "display":
                OpenPage(PanelPage.Display);
                break;
            case "language":
                OpenPage(PanelPage.Language);
                break;
            case "info":
                OpenPage(PanelPage.Info);
                break;
            case "dev":
                OpenPage(PanelPage.DevTools);
                break;
            case "touch-lock":
                // A tap toggles the lock; a hold opens its page (HoldButton).
                ToggleTouchLock();
                break;
            case "rotate":
                var turns = settings.SetOrientation(settings.Values.Orientation + 1);
                trace.Write(TraceSource.Core1, "panel", $"rotate: orientation {turns}");
                break;
        }

        return true;
    }

    /// <summary>
    /// A hold on a panel button past <c>LOCK_HOLD_MS</c>: only the touch lock's has one, and it opens the lock's page. A
    /// shorter press is a tap (<see cref="PressButton"/>).
    /// </summary>
    public bool HoldButton(string button)
    {
        if (State != PanelState.Open || button != "touch-lock")
        {
            return false;
        }

        OpenPage(PanelPage.TouchLock);
        return true;
    }

    /// <summary>A tap on the touch lock page's switch (<c>touch_lock_toggle</c>).</summary>
    public bool TapTouchLockSwitch()
    {
        if (State != PanelState.Page || Page != PanelPage.TouchLock)
        {
            return false;
        }

        ToggleTouchLock();
        return true;
    }

    private void ToggleTouchLock()
    {
        var on = settings.SetTouchLockOn(!settings.Values.TouchLockOn);
        trace.Write(TraceSource.Core1, "panel", $"touch lock {(on ? "on" : "off")}");
    }

    /// <summary>
    /// A sideways swipe closes a page: one opened from the Dev Tools hub returns to the hub (<c>hub_restore</c>), any
    /// other to the panel.
    /// </summary>
    public bool ClosePage()
    {
        if (State != PanelState.Page)
        {
            return false;
        }

        trace.Write(TraceSource.Core1, "panel", $"page {Page} closed");
        if (Page is PanelPage.DevLink or PanelPage.DevInput or PanelPage.DevDraw or PanelPage.DevSystem or PanelPage.DevGestures
            or PanelPage.BenchConfirm)
        {
            Page = PanelPage.DevTools;
            return true;
        }

        Page = PanelPage.None;
        State = PanelState.Open;
        return true;
    }

    public bool SetSlider(string slider, int value)
    {
        if (State == PanelState.Page && Page == PanelPage.TouchLock)
        {
            // Step indices, Off at 0 (POD_TOUCH_HOLD_STEPS_MS).
            var ms = PodSettingsValues.HoldStepsMs[Math.Clamp(value, 0, PodSettingsValues.HoldStepsMs.Count - 1)];
            switch (slider)
            {
                case "lock-volume":
                    settings.SetSliderHoldMs(ms);
                    return true;
                case "lock-mute":
                    settings.SetMuteHoldMs(ms);
                    return true;
                default:
                    return false;
            }
        }

        if (State != PanelState.Page || Page != PanelPage.Display)
        {
            return false;
        }

        switch (slider)
        {
            case "brightness":
                settings.SetBrightness(value);
                return true;
            case "idle-brightness":
                settings.SetDimBrightness(value);
                return true;
            case "dim-after":
                settings.SetIdleDimTimeoutS(IdleTimeoutSteps[Math.Clamp(value, 0, IdleTimeoutSteps.Count - 1)]);
                return true;
            default:
                return false;
        }
    }

    public bool SelectLanguage(byte id)
    {
        if (State != PanelState.Page || Page != PanelPage.Language || !PodLanguages.IsKnown(id))
        {
            return false;
        }

        settings.SetLanguageId(id);
        return true;
    }

    /// <summary>
    /// <c>hub_tap</c>: a button of the Dev Tools hub. A page button opens that page over the hub; Start/Stop toggles Core
    /// 0's recording, Freeze holds the pages, Reset asks Core 0 to zero the peaks.
    /// </summary>
    /// <summary>Raised by the hub's Reset, for what Core 1 records outside the panel (the gesture probe).</summary>
    public event Action? DevToolsReset;

    public bool DevToolsAction(string button)
    {
        if (State != PanelState.Page || Page != PanelPage.DevTools)
        {
            return false;
        }

        switch (button)
        {
            case "bench":
                OpenPage(PanelPage.BenchConfirm);
                return true;
            case "link":
                OpenPage(PanelPage.DevLink);
                return true;
            case "input":
                OpenPage(PanelPage.DevInput);
                return true;
            case "draw":
                OpenPage(PanelPage.DevDraw);
                return true;
            case "system":
                OpenPage(PanelPage.DevSystem);
                return true;
            case "gestures":
                OpenPage(PanelPage.DevGestures);
                return true;
            case "freeze":
                // Holds what the real pages draw; nothing reaches Core 0, so only the state is kept.
                Frozen = !Frozen;
                trace.Write(TraceSource.Core1, "panel", $"dev tools: {(Frozen ? "frozen" : "live")}");
                return true;
            case "record":
                diag.SetRecording(!diag.Recording);
                trace.Write(TraceSource.Core1, "panel", $"dev tools: recording {(diag.Recording ? "on" : "off")}");
                return true;
            case "reset":
                diag.RequestReset();
                DevToolsReset?.Invoke(); // GESTURE PROBE: Core 1's own counters clear now, as dev_tools_reset does
                trace.Write(TraceSource.Core1, "panel", "dev tools: reset peaks");
                return true;
            default:
                return false;
        }
    }

    private void OpenPage(PanelPage page)
    {
        Page = page;
        State = PanelState.Page;
        trace.Write(TraceSource.Core1, "panel", $"page {page} opened");
    }

    private void SettleHidden(string why)
    {
        State = PanelState.Hidden;
        Page = PanelPage.None;
        _pullDy = 0;
        trace.Write(TraceSource.Core1, "panel", $"hidden ({why}); commit requested");
        settings.RequestCommit();
    }
}
