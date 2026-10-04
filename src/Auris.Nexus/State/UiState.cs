namespace Auris.Nexus.State;

/// <summary>
/// The shell's own presentation state — what the window is showing, as opposed to what Auris Service owns. Kept
/// deliberately separate from <see cref="NexusState"/>: nothing here is real-world state, so nothing here is
/// subject to root CLAUDE.md §4.2's single-source-of-truth rule, and mixing the two would blur exactly the line
/// that rule draws.
/// </summary>
public sealed class UiState
{
    private TraceDock _traceDock = TraceDock.Hidden;
    private TraceDock _traceDockPreference = TraceDock.Bottom;

    public event Action? Changed;

    /// <summary>
    /// Where the trace terminal is, if anywhere (docs/nexus/07-release-variants.md §7.3). One state that moves, not three separate surfaces: the
    /// panel is hidden, docked bottom, docked right, or floating, and every control switches between those.
    /// </summary>
    public TraceDock TraceDock
    {
        get => _traceDock;
        set
        {
            if (value is TraceDock.Bottom or TraceDock.Right)
            {
                _traceDockPreference = value;
            }

            Set(ref _traceDock, value);
        }
    }

    /// <summary>
    /// Where the panel lands when it is next docked — the last docked position, or whatever was picked while it
    /// floated. docs/nexus/07-release-variants.md §7.3: the floating panel shows the same position control, "so where it'll land is chosen before
    /// re-docking, not decided for you"; picking a position there must not dock it on the spot.
    /// </summary>
    public TraceDock TraceDockPreference
    {
        get => _traceDockPreference;
        set
        {
            if (value is TraceDock.Bottom or TraceDock.Right)
            {
                Set(ref _traceDockPreference, value);
            }
        }
    }

    public bool TraceOpen => TraceDock != TraceDock.Hidden;

    private bool _notificationsOpen;

    /// <summary>Whether the notification panel is open (docs/nexus/05-screens.md §5.9). Toggled by the bell; closed by a click outside it or Esc.</summary>
    public bool NotificationsOpen
    {
        get => _notificationsOpen;
        set => Set(ref _notificationsOpen, value);
    }

    public const int DefaultTraceBottomSize = 260;
    public const int DefaultTraceRightSize = 340;

    private int _traceBottomSize = DefaultTraceBottomSize;
    private int _traceRightSize = DefaultTraceRightSize;

    /// <summary>The docked terminal's height at the bottom, in CSS pixels — each docked position keeps its own size.</summary>
    public int TraceBottomSize
    {
        get => _traceBottomSize;
        set => Set(ref _traceBottomSize, value);
    }

    /// <summary>The docked terminal's width on the right, in CSS pixels.</summary>
    public int TraceRightSize
    {
        get => _traceRightSize;
        set => Set(ref _traceRightSize, value);
    }

    private void Set<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        Changed?.Invoke();
    }
}

public enum TraceDock
{
    Hidden,
    Bottom,
    Right,
    Floating,
}
