using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod.Firmware.Core1;

/// <summary>
/// src/Auris.Pod/src/core1/core1_main.c's loop body, one <see cref="Tick"/> per iteration: input, then the latest mirror,
/// then the injection drain (only while controllable), then the screen. While the bus is suspended the Pod is dark: no
/// input, no screen updates, until a resume is read (<see cref="StayDark"/>). On <see cref="PodLinkState.Updating"/> it shows
/// the updating screen, reports <see cref="IntentKind.LoaderReady"/> (retried until the ring takes it) and from then on
/// only beats. Core 1 only.
/// </summary>
public sealed class Core1Loop
{
    private readonly Mailbox<RenderState> _state;
    private readonly EventRing<IntentEvent> _intents;
    private readonly EventRing<InjectEvent> _injections;
    private readonly Mailbox<ScreenModel> _screen;
    private readonly PodSettings _settings;
    private readonly IPodTrace _trace;
    private readonly Queue<TouchSample> _touches = new();
    private readonly Lock _touchGate = new();
    private bool _loaderReported;
    private long _lastTouchMs;
    private bool _dark;
    private TouchSample? _lastSample;

    public Core1Loop(
        Mailbox<RenderState> state,
        EventRing<IntentEvent> intents,
        EventRing<InjectEvent> injections,
        Mailbox<ScreenModel> screen,
        PodSettings settings,
        InputTunables input,
        bool devTools,
        DiagControl diag,
        IPodTrace trace)
    {
        _state = state;
        _intents = intents;
        _injections = injections;
        _screen = screen;
        _settings = settings;
        _trace = trace;
        Input = input;
        Panel = new SettingsPanel(settings, input, devTools, diag, trace);
        Main = new MainScreen(settings, input, Panel, intents, trace);
        Panel.DevToolsReset += Main.Probe.Reset;
    }

    public InputTunables Input { get; }

    public SettingsPanel Panel { get; }

    public MainScreen Main { get; }

    public bool Updating { get; private set; }

    /// <summary>The FT6146 interrupt: queues a sample, in physical panel coordinates, for the next tick. Any thread.</summary>
    public void QueueTouch(TouchSample sample)
    {
        lock (_touchGate)
        {
            _touches.Enqueue(sample);
        }
    }

    /// <summary>Runs <paramref name="action"/> on Core 1 at the next tick: the panel's semantic actions.</summary>
    public void Post(Action action)
    {
        lock (_touchGate)
        {
            _posted.Enqueue(action);
        }
    }

    private readonly Queue<Action> _posted = new();

    public void Tick(long nowMs)
    {
        if (Updating)
        {
            ReportLoaderReady();
            return;
        }

        if (_dark && !StayDark(nowMs))
        {
            return;
        }

        foreach (var sample in DrainTouches())
        {
            _lastTouchMs = sample.TimeMs;
            _lastSample = Rotate(sample, _settings.Values.Orientation);
            Main.OnTouch(_lastSample.Value);
        }

        foreach (var action in DrainPosted())
        {
            _lastTouchMs = nowMs;
            action();
        }

        // A set Core 0 adopted from a Bulk transfer. The arc reads its rate live here, and the read period is not emulated,
        // so there is nothing for main_screen_apply_tunables or lv_port to push.
        if (Input.TakeUpdate())
        {
            _trace.Write(TraceSource.Core1, "tunables", "input tunables adopted");
        }

        var snapshot = _state.Read();
        if (snapshot.LinkState == PodLinkState.Updating)
        {
            Updating = true;
            _trace.Write(TraceSource.Core1, "view", "updating screen on the panel");
            Publish(nowMs, updating: true);
            ReportLoaderReady();
            return;
        }

        if (snapshot.BusSuspended)
        {
            _dark = true;
            DrainTouches();
            _trace.Write(TraceSource.Core1, "power", "dark: panel and touch off");
            Publish(nowMs, updating: false);
            return;
        }

        Main.ApplyState(snapshot);

        // Popped only while its whole bracket fits (docs/pod/03-multicore.md §3.5): one that does not stays and replays later.
        while (snapshot.Controllable && Main.IntentRingHasRoom(3) && _injections.TryPop(out var inject))
        {
            _trace.Write(TraceSource.Core1, "inject-replay", $"{inject.Kind} {inject.Value}");
            Emit(IntentKind.ChangeStart, (ushort)(inject.Kind == InjectKind.Volume ? BracketKind.Volume : BracketKind.Mute));
            Emit(inject.Kind == InjectKind.Volume ? IntentKind.VolumeDelta : IntentKind.MuteDelta, inject.Value);
            Emit(IntentKind.ChangeEnd);
        }

        Publish(nowMs, updating: false);
    }

    /// <summary>
    /// <c>stay_dark</c>: while the bus is suspended touch is off, so samples are dropped. Returns true on the tick the resume
    /// (or the loader's request) is read: a finger down at the suspend is released, and the wake counts as activity.
    /// </summary>
    private bool StayDark(long nowMs)
    {
        var snapshot = _state.Read();
        DrainTouches();
        if (snapshot.BusSuspended && snapshot.LinkState != PodLinkState.Updating)
        {
            return false;
        }

        _dark = false;
        _lastTouchMs = nowMs;
        _trace.Write(TraceSource.Core1, "power", "awake: panel and touch on");
        if (_lastSample is { Pressed: true } held)
        {
            _lastSample = held with { Pressed = false, TimeMs = nowMs };
            Main.OnTouch(_lastSample.Value);
        }

        return true;
    }

    private void ReportLoaderReady()
    {
        if (!_loaderReported)
        {
            _loaderReported = _intents.TryPush(new IntentEvent(IntentKind.LoaderReady));
        }
    }

    private void Emit(IntentKind kind, ushort value = 0)
    {
        if (!_intents.TryPush(new IntentEvent(kind, value)))
        {
            _trace.Write(TraceSource.Core1, "ring-full", $"intent ring refused {kind}");
        }
    }

    private List<TouchSample> DrainTouches()
    {
        lock (_touchGate)
        {
            var samples = _touches.ToList();
            _touches.Clear();
            return samples;
        }
    }

    private List<Action> DrainPosted()
    {
        lock (_touchGate)
        {
            var actions = _posted.ToList();
            _posted.Clear();
            return actions;
        }
    }

    /// <summary>The UI is drawn rotated by <c>orientation</c> quarter-turns clockwise; touch is mapped back into it (docs/pod/04-display-rendering.md §4.12).</summary>
    private static TouchSample Rotate(TouchSample s, int quarterTurns)
    {
        var (x, y) = (s.X, s.Y);
        for (var i = 0; i < quarterTurns; i++)
        {
            (x, y) = (y, PanelGeometry.Size - 1 - x);
        }

        return s with { X = x, Y = y };
    }

    private void Publish(long nowMs, bool updating)
    {
        var settings = _settings.Values;
        var view = updating ? ScreenView.Updating : Main.View;
        var dimmed = settings.IdleDimTimeoutS > 0 && nowMs - _lastTouchMs >= settings.IdleDimTimeoutS * 1000L;
        var model = new ScreenModel
        {
            View = view,
            StatusText = Strings.For(view, settings.LanguageId),
            VolumePercent = Main.VolumePercent,
            Muted = Main.Muted,
            Glyph = Main.Flow == Contracts.Protocol.AudioNameFlow.Render ? "speaker" : "mic",
            NameLabel = Main.PodName.Length > 0 ? Main.PodName : "Auris Pod",
            Alias = Main.Alias,
            MutePressed = Main.MutePressed,
            ArcPressed = Main.ArcPressed,
            ArcArmed = Main.ArcArmed,
            MuteHoldPending = Main.MuteHoldPending,
            TouchLockIcon = view == ScreenView.Controls && settings.TouchLockOn,
            AdoptionHeld = Main.AdoptionHeld,
            Panel = Panel.State,
            PanelOffsetPercent = Panel.OffsetPercent,
            Page = Panel.Page,
            PanelButtons = Panel.Buttons,
            Settings = settings,
            Dimmed = dimmed,
            Dark = _dark,
            EffectiveBrightness = dimmed ? settings.Brightness * settings.DimBrightness / 100 : settings.Brightness,
            LastTouchMs = _lastTouchMs,
        };

        if (!SameScreen(model, _screen.Read()))
        {
            _screen.Publish(model);
        }
    }

    private static bool SameScreen(ScreenModel a, ScreenModel b) =>
        a with { PanelButtons = b.PanelButtons } == b && a.PanelButtons.SequenceEqual(b.PanelButtons);
}
