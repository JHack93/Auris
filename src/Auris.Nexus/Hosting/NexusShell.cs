using System.Windows;
using Auris.Nexus.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Which windows exist and when (src/Auris.Nexus/CLAUDE.md §3.3): the splash first, then — once startup succeeds —
/// the main window, opened already populated, with the splash closing behind it. Closing the main window ends the app.
/// </summary>
public sealed class NexusShell(IServiceProvider services, NexusWindow window, LocalSettingsStore settings, ILogger<NexusShell> logger)
{
    private SplashWindow? _splash;
    private MainWindow? _main;

    public void Start()
    {
        _splash = new SplashWindow(services);
        Application.Current.MainWindow = _splash;
        _splash.Show();
    }

    /// <summary>§3.3 step 4. The main window becomes the application's main window before the splash closes, so
    /// closing the splash is never taken for the app shutting down.</summary>
    public void ShowMain() => Application.Current.Dispatcher.Invoke(() =>
    {
        if (_main is not null)
        {
            return;
        }

        _main = new MainWindow(services);
        NexusWindow.RestoreBounds(_main, settings);
        window.Attach(_main);

        // §10: where the window ended up, saved while it still exists — the one moment its bounds are readable. The
        // first close is held back until the save has finished, then repeated: blocking on the save here instead would
        // deadlock, because its continuation needs this same UI thread (root §10.1).
        var boundsSaved = false;
        var main = _main;
        main.Closing += async (_, e) =>
        {
            if (boundsSaved)
            {
                return;
            }

            e.Cancel = true;
            await window.SaveBoundsAsync(main, settings);
            boundsSaved = true;
            main.Close();
        };

        Application.Current.MainWindow = _main;
        _main.Show();
        _main.Activate();

        _splash?.Close();
        _splash = null;
#if AURIS_DEV_TOOLS
        // §7.3: the undocked trace terminal is a window owned by this one, opened and closed by the dock state.
        services.GetRequiredService<TraceWindowHost>().Attach(_main);
#endif
        logger.LogInformation("Main window opened");
    });

    /// <summary>The splash's Quit, after a startup failure the user chose not to retry.</summary>
    public void Quit() => Application.Current.Dispatcher.Invoke(() => Application.Current.Shutdown());

    /// <summary>§3.2: a second launch asked this instance to come forward.</summary>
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
