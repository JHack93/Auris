namespace Auris.Nexus.Components.Icons;

/// <summary>
/// Every icon Nexus shows, named for what it means where it is used, never for what it looks like (docs/nexus/08-theming.md §8.8). Two names
/// may share a drawing today — a Pod that is offline and a lost Service connection are both a plug — and each stays
/// its own name so one can be redrawn later without touching the pages that use it.
/// </summary>
public enum IconName
{
    // Navigation rail and the entities it lists.
    Dashboard,
    Pods,
    Pod,
    SoundCards,
    Settings,

    // A sound card by flow, and its muted state.
    Microphone,
    MicrophoneMuted,
    Speaker,
    SpeakerMuted,

    // Status.
    StatusOk,
    StatusIdle,
    Handshaking,
    FirmwareUpdating,
    InLoader,
    Warning,
    Error,
    NotFound,
    Offline,
    CardUnavailable,
    Unpaired,
    ServiceDisconnected,
    Saved,
    DevNote,

    // Actions.
    PairCard,
    Rescan,
    CreatePod,
    ReconnectPod,
    Reconnecting,
    RestartPending,
    ResetToDefault,
    Search,
    Dismiss,
    Link,
    Back,
    OpenDetail,
    Firmware,

    // Notifications (docs/nexus/05-screens.md §5.9): the bell, and the bell while a condition is still active.
    Notifications,
    NotificationsActive,

    // The Info page.
    Info,
    Copy,
    OpenFolder,
    OpenExternal,

    // Plain chevrons, kept in every direction for whatever needs one next.
    ChevronLeft,
    ChevronRight,
    ChevronUp,
    ChevronDown,

    // Window controls.
    WindowMinimize,
    WindowMaximize,
    WindowRestore,
    WindowClose,

    // Trace terminal (developer builds).
    Terminal,
    TraceClear,
    TraceClose,
    DockBottom,
    DockRight,
    DockWindow,
}

/// <summary>How a glyph is painted: filled shapes (Fluent's own style) or lines at a given width.</summary>
public enum IconPaint
{
    Fill,
    Stroke,
}

/// <summary>
/// One drawing: the SVG content, the grid it is drawn on, how it is painted, and whether it turns — a spinner is a
/// property of the drawing, not something every caller has to remember to ask for.
/// </summary>
public sealed record IconGlyph(string ViewBox, IconPaint Paint, string Markup, double StrokeWidth = 0, bool Spins = false)
{
    /// <summary>
    /// Stands in the markup for an element id (a mask, say). <see cref="Icon"/> replaces it with an id of its own, so
    /// the same glyph drawn twice on a page never repeats an id.
    /// </summary>
    public const string IdToken = "{id}";
}

/// <summary>
/// A complete icon set. The one in use is registered once (<c>AddNexusUi</c>); <see cref="Icon"/> draws whatever it
/// returns. A set must supply every <see cref="IconName"/> — <c>IconSetTests</c> fails the build otherwise.
/// </summary>
public interface IIconSet
{
    IconGlyph Get(IconName name);
}
