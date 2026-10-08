using System.Windows;
using Auris.Nexus.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Which windows exist and when (docs/nexus/03-lifecycle.md §3.3): the splash first, then — once startup succeeds —
/// the main window, opened already populated, with the splash closing behind it. Closing the main window ends the app.
/// </summary>
public sealed class NexusShell(IServiceProvider services, NexusWindow window, UiStateStore uiState, Theming.ThemeService theme, ILogger<NexusShell> logger)
{
    private SplashWindow? _splash;
    private MainWindow? _main;

    public void Start()
    {
        _splash = new SplashWindow(services);
        Application.Current.MainWindow = _splash;
        _splash.Show();
    }

    /// <summary>docs/nexus/03-lifecycle.md §3.3 step 4. The main window becomes the application's main window before the splash closes, so
    /// closing the splash is never taken for the app shutting down.</summary>
    public void ShowMain() => Application.Current.Dispatcher.Invoke(() =>
    {
        if (_main is not null)
        {
            return;
        }

        _main = new MainWindow(services);
        NexusWindow.RestoreBounds(_main, uiState, theme.Scale);
        window.Attach(_main);

        // docs/nexus/10-settings-logs.md §10: where the window was left, saved as soon as a move or resize ends and on every maximise/restore — so a
        // crash or a power loss loses nothing — and once more on close.
        var main = _main;
        MoveResizeWatcher.OnMoveResizeEnded(main, () => _ = window.SaveBoundsAsync(main, uiState));
        main.StateChanged += (_, _) => _ = window.SaveBoundsAsync(main, uiState);

        // The close-time save runs while the window still exists — the one moment its bounds are readable. If it has
        // to write, the first close is held back until the write has finished, then repeated: blocking on it here
        // instead would deadlock, because its continuation needs this same UI thread (root CLAUDE.md §10.1). If nothing changed
        // since the last save it completes at once, and the close simply goes ahead — repeating it from inside this
        // handler is not allowed while the window is still closing.
        var boundsSaved = false;
        main.Closing += async (_, e) =>
        {
            if (boundsSaved)
            {
                return;
            }

            var save = window.SaveBoundsAsync(main, uiState);
            boundsSaved = true;
            if (save.IsCompleted)
            {
                return;
            }

            e.Cancel = true;
            await save;
            main.Close();
        };

        Application.Current.MainWindow = _main;
        _main.Show();
        _main.Activate();

        _splash?.Close();
        _splash = null;
#if AURIS_DEV_TOOLS
        // docs/nexus/07-release-variants.md §7.3: the undocked trace terminal is a window owned by this one, opened and closed by the dock state.
        services.GetRequiredService<TraceWindowHost>().Attach(_main);
#endif
        logger.LogInformation("Main window opened");
    });

    /// <summary>The splash's Quit, after a startup failure the user chose not to retry.</summary>
    public void Quit() => Application.Current.Dispatcher.Invoke(() => Application.Current.Shutdown());

    /// <summary>docs/nexus/03-lifecycle.md §3.2: a second launch asked this instance to come forward.</summary>
    public void BringToFront() => Application.Current.Dispatcher.Invoke(() =>
    {
        Window? target = _main ?? (Window?)_splash;
        if (target is null)
        {
            return;
        }

        if (target.WindowState == WindowState.Minimized)
        {
            target.WindowState = WindowState.Normal;
        }

        target.Activate();
        target.Topmost = true;
        target.Topmost = false;
    });
}
