using System.Drawing;
using Auris.Nexus.Settings;
using Microsoft.Extensions.Logging;
using Photino.NET;

namespace Auris.Nexus.Hosting;

/// <summary>
/// The custom titlebar's other half (src/Auris.Nexus/CLAUDE.md §3.5): with the native chrome hidden, minimise,
/// maximise, close, and dragging the window all become this app's own job, and a Razor component cannot reach the
/// OS window directly. Everything the titlebar can do to the window goes through here.
///
/// It also owns the splash → main transition (§3.3). Photino.Blazor 4.0.13 hosts exactly one Blazor window — there
/// is no second <c>PhotinoBlazorApp</c>, and <c>WindowManager</c> is a single web-view manager, not a factory — so
/// the splash is this window at splash size showing the splash route, which then grows into the main window rather
/// than a second window opening beside it. What the user sees matches §3.3; the window count does not. Recorded in
/// that section's own terms rather than quietly: a genuinely separate splash window needs multi-window support the
/// package does not have.
/// </summary>
public sealed class NexusWindow(ILogger<NexusWindow> logger)
{
    public const int SplashWidth = 440;
    public const int SplashHeight = 300;
    public const int MainWidth = 1180;
    public const int MainHeight = 760;
    public const int MinWidth = 900;
    public const int MinHeight = 600;

    private PhotinoWindow? _window;

    /// <summary>Raised after <see cref="ToggleMaximize"/> so the titlebar can swap its restore/maximise icon.</summary>
    public event Action? StateChanged;

    public bool IsMaximized => _window?.Maximized ?? false;

    public void Attach(PhotinoWindow window)
    {
        _window = window;
        window.RegisterMaximizedHandler((_, _) => StateChanged?.Invoke());
        window.RegisterMinimizedHandler((_, _) => StateChanged?.Invoke());
    }

    public void Minimize() => _window?.SetMinimized(true);

    public void ToggleMaximize()
    {
        if (_window is null)
        {
            return;
        }

        _window.SetMaximized(!_window.Maximized);
        StateChanged?.Invoke();
    }

    public void Close() => _window?.Close();

    /// <summary>
    /// Moves the window by a delta the WebView reported from a pointer drag. A delta, not an absolute position:
    /// the web view's own coordinate space is not the desktop's under per-monitor DPI scaling, so an absolute
    /// value read there would land the window somewhere else on a mixed-DPI desktop (§13's unverified item).
    /// </summary>
    public void MoveBy(int dx, int dy)
    {
        if (_window is null || _window.Maximized)
        {
            return;
        }

        _window.SetLocation(new Point(_window.Left + dx, _window.Top + dy));
    }

    /// <summary>
    /// §3.3's last step: the splash closes and the main window opens already populated. Here that is one window
    /// growing — restored to the size and position the user left it at (§10's window-bounds setting), or centred
    /// at the default size the first time.
    /// </summary>
    public void GrowToMainWindow(LocalSettingsStore settings)
    {
        if (_window is null)
        {
            return;
        }

        _window.SetMinSize(MinWidth, MinHeight);
        _window.SetResizable(true);

        var bounds = WindowBounds.Parse(settings.Get(LocalSettingsCatalog.WindowBoundsKey));
        if (bounds is { } saved && saved.IsUsable)
        {
            logger.LogDebug("Restoring window bounds {Bounds}", saved);
            _window.SetSize(saved.Width, saved.Height);
            _window.SetLocation(new Point(saved.X, saved.Y));
        }
        else
        {
            _window.SetSize(MainWidth, MainHeight);
            _window.Center();
        }
    }

    /// <summary>
    /// Saves where the window ended up, so the next launch opens there. Called on shutdown rather than on every
    /// move: these are preferences, and a settings file rewritten on each frame of a window drag is a worse trade
    /// than losing the position if the process is killed outright.
    /// </summary>
    public async Task SaveBoundsAsync(LocalSettingsStore settings)
    {
        if (_window is null || _window.Maximized || _window.Minimized)
        {
            return;
        }

        var bounds = new WindowBounds(_window.Left, _window.Top, _window.Width, _window.Height);

        try
        {
            await settings.SetAsync(LocalSettingsCatalog.WindowBoundsKey, bounds.ToString());
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't save the window position");
        }
    }
}

/// <summary>The <c>x,y,width,height</c> string behind <see cref="LocalSettingsCatalog.WindowBoundsKey"/>.</summary>
public readonly record struct WindowBounds(int X, int Y, int Width, int Height)
{
    public bool IsUsable => Width >= NexusWindow.MinWidth && Height >= NexusWindow.MinHeight;

    public static WindowBounds? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var parts = value.Split(',');
        if (parts.Length != 4)
        {
            return null;
        }

        var numbers = new int[4];
        for (var i = 0; i < 4; i++)
        {
            if (!int.TryParse(parts[i], out numbers[i]))
            {
                return null;
            }
        }

        return new WindowBounds(numbers[0], numbers[1], numbers[2], numbers[3]);
    }

    public override string ToString() => $"{X},{Y},{Width},{Height}";
}
