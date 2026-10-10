#if AURIS_DEV_TOOLS
using System.Windows;
using Auris.Nexus.State;
using Auris.Nexus.Trace;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Opens and closes the undocked trace window (docs/nexus/07-release-variants.md §7.3) by following <see cref="UiState.TraceDock"/> — the one state
/// that says where the terminal is — so Undock, Dock and Close stay exactly the actions they already were, and no
/// component needs to know a window is involved. It also remembers where the terminal was left: the docked position,
/// the size at each docked position and the undocked window's bounds, saved as they change and restored at startup,
/// so re-docking or re-undocking brings it back as it was. Developer builds only, like the terminal itself.
/// </summary>
public sealed class TraceWindowHost(
    IServiceProvider services,
    UiState ui,
    TraceController trace,
    UiStateStore store,
    ILogger<TraceWindowHost> logger)
{
    private Window? _owner;
    private TraceWindow? _window;
    private (TraceDock Dock, int Bottom, int Right) _saved;

    /// <summary>
    /// Restores the remembered layout and starts following the dock state, once the main window — the trace window's
    /// owner — exists. <c>ui-state.json</c> has been read by then (docs/nexus/03-lifecycle.md §3.3).
    /// </summary>
    public void Attach(Window owner)
    {
        _owner = owner;

        // Where it docks and how big, not whether it is open: opening the terminal is always the user's action (docs/nexus/07-release-variants.md §7.3).
        var saved = store.Current;
        ui.TraceDockPreference = saved.TraceDock == TraceDock.Right ? TraceDock.Right : TraceDock.Bottom;
        ui.TraceBottomSize = saved.TraceBottomSize is int bottom and > 0 ? bottom : UiState.DefaultTraceBottomSize;
        ui.TraceRightSize = saved.TraceRightSize is int right and > 0 ? right : UiState.DefaultTraceRightSize;
        _saved = Layout();

        ui.Changed += () => owner.Dispatcher.Invoke(OnUiChanged);
        Sync();
    }

    /// <summary>Raised when the undocked window is maximised, restored or minimised, so its maximise button can swap its icon.</summary>
    public event Action? StateChanged;

    public bool IsMaximized => _window?.WindowState == WindowState.Maximized;

    /// <summary>The panel header's first press while undocked: Windows' own move loop, as the titlebar's (docs/nexus/03-lifecycle.md §3.5).</summary>
    public void BeginDrag()
    {
        if (_window is not null)
        {
            WindowFrame.BeginCaptionDrag(_window);
        }
    }

    /// <summary>The header's double-click and its maximise button while undocked.</summary>
    public void ToggleMaximize()
    {
        if (_window is not null)
        {
            WindowFrame.ToggleMaximize(_window);
        }
    }

    private (TraceDock Dock, int Bottom, int Right) Layout() => (ui.TraceDockPreference, ui.TraceBottomSize, ui.TraceRightSize);

    private void OnUiChanged()
    {
        Sync();

        var layout = Layout();
        if (layout == _saved)
        {
            return;
        }

        _saved = layout;
        _ = store.UpdateAsync(state => state with
        {
            TraceDock = layout.Dock,
            TraceBottomSize = layout.Bottom,
            TraceRightSize = layout.Right,
        });
    }

    private void SaveWindowBounds(TraceWindow window)
    {
        var bounds = window.CurrentBounds();
        _ = store.UpdateAsync(state => state with { TraceWindow = bounds });
    }

    private void Sync()
    {
        if (ui.TraceDock == TraceDock.Floating)
        {
            Open();
        }
        else
        {
            CloseWindow();
        }
    }

    private void Open()
    {
        if (_window is not null || _owner is null)
        {
            return;
        }

        var window = new TraceWindow(services, _owner, store.Current.TraceWindow);

        // Saved at the end of each move or resize, and on close — read while the window still exists, since a closed
        // window reports nothing useful. Closing covers every way it goes: Dock, the panel's close, Alt+F4, and the
        // main window taking it with it.
        MoveResizeWatcher.OnMoveResizeEnded(window, () => SaveWindowBounds(window));
        window.Closing += (_, _) => SaveWindowBounds(window);
        window.Closed += async (_, _) => await OnClosedAsync(window);
        window.StateChanged += (_, _) => StateChanged?.Invoke();
        _window = window;
        window.Show();
        logger.LogInformation("Trace window opened");
    }

    private void CloseWindow()
    {
        if (_window is { } window)
        {
            _window = null;
            window.Close();
        }
    }

    /// <summary>
    /// Closed from outside the panel's own controls — Alt+F4, or the main window closing and taking its owned window
    /// with it. Alt+F4 means what the panel's close button means: the terminal goes away and its subscription stops.
    /// A close this host asked for (Dock, or the panel's close button) has already cleared <see cref="_window"/>.
    /// </summary>
    private async Task OnClosedAsync(TraceWindow window)
    {
        logger.LogInformation("Trace window closed");
        if (!ReferenceEquals(_window, window))
        {
            return;
        }

        _window = null;
        if (ui.TraceDock == TraceDock.Floating && _owner is { IsLoaded: true, IsVisible: true })
        {
            ui.TraceDock = TraceDock.Hidden;
            try
            {
                await trace.StopAsync();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Couldn't stop the trace subscription after its window closed");
            }
        }
    }
}
#endif
