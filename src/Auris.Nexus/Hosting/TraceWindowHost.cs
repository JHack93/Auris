#if AURIS_DEV_TOOLS
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Auris.Nexus.Settings;
using Auris.Nexus.State;
using Auris.Nexus.Trace;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Opens and closes the undocked trace window (§7.3) by following <see cref="UiState.TraceDock"/> — the one state
/// that says where the terminal is — so Undock, Dock and Close stay exactly the actions they already were, and no
/// component needs to know a window is involved. It also remembers where the terminal was left: the docked position,
/// the size at each docked position and the undocked window's bounds, saved as they change and restored at startup,
/// so re-docking or re-undocking brings it back as it was. Developer builds only, like the terminal itself.
/// </summary>
public sealed class TraceWindowHost(
    IServiceProvider services,
    UiState ui,
    TraceController trace,
    LocalSettingsStore settings,
    ILogger<TraceWindowHost> logger)
{
    private Window? _owner;
    private TraceWindow? _window;
    private (TraceDock Dock, int Bottom, int Right) _saved;

    /// <summary>
    /// Restores the remembered layout and starts following the dock state, once the main window — the trace window's
    /// owner — exists. The settings file has been read by then (§3.3).
    /// </summary>
    public void Attach(Window owner)
    {
        _owner = owner;

        ui.TraceDockPreference = settings.Get(LocalSettingsCatalog.TraceDockKey) == "right" ? TraceDock.Right : TraceDock.Bottom;
        ui.TraceBottomSize = ReadSize(LocalSettingsCatalog.TraceBottomSizeKey, UiState.DefaultTraceBottomSize);
        ui.TraceRightSize = ReadSize(LocalSettingsCatalog.TraceRightSizeKey, UiState.DefaultTraceRightSize);
        _saved = Layout();

        ui.Changed += () => owner.Dispatcher.Invoke(OnUiChanged);
        Sync();
    }

    /// <summary>The panel header's pointerdown while undocked: Windows' own move loop, as the titlebar's (§3.5).</summary>
    public void BeginDrag()
    {
        if (_window is null || Mouse.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            _window.DragMove();
        }
        catch (InvalidOperationException ex)
        {
            logger.LogDebug(ex, "Trace window drag not started: the button was released first");
        }
    }

    private (TraceDock Dock, int Bottom, int Right) Layout() => (ui.TraceDockPreference, ui.TraceBottomSize, ui.TraceRightSize);

    private int ReadSize(string key, int fallback) =>
        int.TryParse(settings.Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) && size > 0 ? size : fallback;

    private void OnUiChanged()
    {
        Sync();

        var layout = Layout();
        if (layout == _saved)
        {
            return;
        }

        var previous = _saved;
        _saved = layout;
        if (layout.Dock != previous.Dock)
        {
            Save(LocalSettingsCatalog.TraceDockKey, layout.Dock == TraceDock.Right ? "right" : "bottom");
        }

        if (layout.Bottom != previous.Bottom)
        {
            Save(LocalSettingsCatalog.TraceBottomSizeKey, layout.Bottom.ToString(CultureInfo.InvariantCulture));
        }

        if (layout.Right != previous.Right)
        {
            Save(LocalSettingsCatalog.TraceRightSizeKey, layout.Right.ToString(CultureInfo.InvariantCulture));
        }
    }

    // async void on purpose: called from UI event handlers with nothing to hand a task to; every failure is caught here.
    private async void Save(string key, string value)
    {
        try
        {
            await settings.SetAsync(key, value);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't remember the trace terminal layout ({Key})", key);
        }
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

        var window = new TraceWindow(services, _owner, WindowBounds.Parse(settings.Get(LocalSettingsCatalog.TraceWindowBoundsKey)));

        // Read while the window still exists: a closed window reports nothing useful. Covers every way it closes —
        // Dock, the panel's close, Alt+F4, and the main window taking it with it.
        window.Closing += (_, _) => Save(LocalSettingsCatalog.TraceWindowBoundsKey, window.CurrentBounds().ToString());
        window.Closed += async (_, _) => await OnClosedAsync(window);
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
