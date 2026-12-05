namespace Auris.VirtualPod.Firmware.Core1;

/// <summary>The panel: 466×466 px, round, centred at (233, 233) (docs/pod/04-display-rendering.md §4.1).</summary>
public static class PanelGeometry
{
    public const int Size = 466;
    public const int Center = Size / 2;

    // src/Auris.Pod/src/ui/main_screen.c's derived geometry.
    public const int ArcOuterD = 452;
    public const int ArcWidth = 24;
    public const int ArcRotation = 135;
    public const int ArcRangeDeg = 270;
    public const int ArcInnerR = (ArcOuterD / 2) - ArcWidth; // 202
    public const int TouchGap = 14;
    public const int TouchR = ArcInnerR - TouchGap; // 188

    /// <summary>The arc works in percent (<c>ARC_MAX</c>); one percent is 100 bp on the wire.</summary>
    public const int ArcMax = 100;
    public const int BpPerPercent = 10000 / ArcMax;

    /// <summary>
    /// A point on the arc's centre line that the arc reads as <paramref name="percent"/>, in UI coordinates (orientation 0).
    /// Aimed a little past the value's first degree, since the arc truncates the angle (<c>lv_map</c>) and the point is
    /// rounded to a pixel.
    /// </summary>
    public static (int X, int Y) ArcPoint(int percent)
    {
        var sweep = Math.Min(ArcRangeDeg, Math.Ceiling(Math.Clamp(percent, 0, ArcMax) * ArcRangeDeg / (double)ArcMax) + 0.4);
        return SweepPoint(sweep);
    }

    /// <summary>The point at <paramref name="sweepDeg"/> into the sweep (negative or past 270 lands in the dead gap).</summary>
    public static (int X, int Y) SweepPoint(double sweepDeg)
    {
        var radius = ArcInnerR + (ArcWidth / 2.0);
        var angle = (ArcRotation + sweepDeg) * Math.PI / 180;
        return ((int)Math.Round(Center + (radius * Math.Cos(angle))), (int)Math.Round(Center + (radius * Math.Sin(angle))));
    }

    /// <summary>A UI point drawn rotated <paramref name="quarterTurns"/> clockwise, as a physical panel point.</summary>
    public static (int X, int Y) ToPhysical((int X, int Y) ui, int quarterTurns)
    {
        var (x, y) = ui;
        for (var i = 0; i < quarterTurns; i++)
        {
            (x, y) = (Size - 1 - y, x);
        }

        return (x, y);
    }
}

/// <summary>One touch sample, as <c>lv_port.c</c>'s touch queue delivers it: a point and whether a finger is down, with its capture time.</summary>
public readonly record struct TouchSample(int X, int Y, bool Pressed, long TimeMs);

/// <summary><c>main_screen.c</c>'s <c>view_t</c>, plus the updating screen that replaces everything on the way into the loader.</summary>
public enum ScreenView
{
    Controls,
    NoService,
    BadFirmware,
    NoPairing,
    NoEndpoint,
    Unanswered,
    Updating,

    /// <summary><c>VIEW_TRANSFER</c>: a Bulk transfer holds normal operation off, under a spinner.</summary>
    Configuring,

    /// <summary><c>VIEW_CONNECTING</c>: the handshake is accepted and the first <c>StateSync</c> is not in yet, under a spinner.</summary>
    Connecting,

    /// <summary><c>VIEW_OUTDATED_PC</c>: rejected because Service expects an older protocol; the PC software is the side to update.</summary>
    OutdatedPc,
}

public enum PanelState
{
    Hidden,
    Following,
    Open,
    Page,
}

public enum PanelPage
{
    None,
    Display,
    Language,
    Info,
    TouchLock,

    /// <summary>The Dev Tools hub; the pages below open over it and close back to it.</summary>
    DevTools,
    DevLink,
    DevInput,
    DevDraw,
    DevSystem,
    DevGestures, // GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8)
    BenchConfirm,
}

/// <summary>
/// What the panel would show, published by Core 1 whenever it changes: the emulated display. A GUI draws this and
/// nothing else (docs/service/09-debug-bridge.md §9.2) — it never reads Core 0's state, exactly as the real panel cannot.
/// </summary>
public sealed record ScreenModel
{
    public ScreenView View { get; init; } = ScreenView.NoService;

    /// <summary>The status line of a fault view, in the Pod's current language; empty on the controls.</summary>
    public string StatusText { get; init; } = "";

    /// <summary>What the arc shows, in percent: provisional after a gesture until a confirmation is adopted.</summary>
    public int VolumePercent { get; init; }

    /// <summary>What the mute disc shows; provisional like the volume.</summary>
    public bool Muted { get; init; }

    /// <summary>The glyph's device: <c>mic</c> or <c>speaker</c>, chosen by the AudioName flow.</summary>
    public string Glyph { get; init; } = "mic";

    /// <summary>The label under the arc: the Pod's own name, or <c>Auris Pod</c>.</summary>
    public string NameLabel { get; init; } = "Auris Pod";

    /// <summary>The endpoint's alias, shown at the settings panel's bottom while the view is the controls.</summary>
    public string Alias { get; init; } = "";

    public bool MutePressed { get; init; }
    public bool ArcPressed { get; init; }

    /// <summary>Touch lock: the arc is drawn thicker, a locked press having reached its hold time.</summary>
    public bool ArcArmed { get; init; }

    /// <summary>Touch lock: the mute's hold ring is filling.</summary>
    public bool MuteHoldPending { get; init; }

    /// <summary>Touch lock: its icon beside the link indicator (on, and the controls showing).</summary>
    public bool TouchLockIcon { get; init; }

    /// <summary>A confirmation is waiting for the finger to lift before it is adopted.</summary>
    public bool AdoptionHeld { get; init; }

    public PanelState Panel { get; init; }

    /// <summary>How far the panel is down, 0..100 percent, while it follows the finger.</summary>
    public int PanelOffsetPercent { get; init; }

    public PanelPage Page { get; init; }

    /// <summary>The panel's buttons in order; the dev build adds <c>dev</c> and <c>bench</c>.</summary>
    public IReadOnlyList<string> PanelButtons { get; init; } = [];

    public required PodSettingsValues Settings { get; init; }

    /// <summary>Brightness on the user scale actually applied: the idle level after the timeout.</summary>
    public int EffectiveBrightness { get; init; }

    public bool Dimmed { get; init; }

    /// <summary>The panel and touch are off: the bus is suspended (docs/pod/02-usb-transport.md §2.10).</summary>
    public bool Dark { get; init; }

    public long LastTouchMs { get; init; }
}
