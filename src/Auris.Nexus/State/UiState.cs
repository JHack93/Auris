namespace Auris.Nexus.State;

/// <summary>
/// The shell's own presentation state — what the window is showing, as opposed to what Auris Service owns. Kept
/// deliberately separate from <see cref="NexusState"/>: nothing here is real-world state, so nothing here is
/// subject to root CLAUDE.md §4.2's single-source-of-truth rule, and mixing the two would blur exactly the line
/// that rule draws.
/// </summary>
public sealed class UiState
{
    private ShellPhase _phase = ShellPhase.Starting;
    private string? _startupError;
    private TraceDock _traceDock = TraceDock.Hidden;

    public event Action? Changed;

    /// <summary>Splash or main shell (§3.3) — one window playing both parts; see <c>Hosting/NexusWindow.cs</c>.</summary>
    public ShellPhase Phase
    {
        get => _phase;
        set => Set(ref _phase, value);
    }

    /// <summary>Set when startup gave up, so the splash can explain itself instead of spinning forever (§3.3).</summary>
    public string? StartupError
    {
        get => _startupError;
        set => Set(ref _startupError, value);
    }

    /// <summary>
    /// Where the trace terminal is, if anywhere (§7.3). One state that moves, not three separate surfaces: the
    /// panel is hidden, docked bottom, docked right, or floating, and every control switches between those.
    /// </summary>
    public TraceDock TraceDock
    {
        get => _traceDock;
        set => Set(ref _traceDock, value);
    }

    public bool TraceOpen => TraceDock != TraceDock.Hidden;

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

public enum ShellPhase
{
    Starting,
    Ready,
    Failed,
}

public enum TraceDock
{
    Hidden,
    Bottom,
    Right,
    Floating,
}
