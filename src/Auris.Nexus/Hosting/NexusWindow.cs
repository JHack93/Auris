using System.Windows;
using System.Windows.Input;
using Auris.Nexus.Settings;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Hosting;

/// <summary>
/// The custom titlebar's other half (src/Auris.Nexus/CLAUDE.md §3.5): with the caption hidden, minimise, maximise,
/// close and dragging are this app's controls, and a Razor component cannot reach the OS window on its own. Everything
/// the titlebar does to the main window goes through here.
///
/// Since the move to WPF (§2) each of these is the window's own native operation, not an imitation of one: maximise
/// fills the work area and leaves the taskbar alone, and a drag is Windows' own move loop — Snap included — rather
/// than a stream of position deltas reported from JavaScript.
/// </summary>
public sealed class NexusWindow(ILogger<NexusWindow> logger)
{
    public const int SplashWidth = 440;
    public const int SplashHeight = 300;
    public const int MainWidth = 1180;
    public const int MainHeight = 760;
    public const int MinWidth = 900;
    public const int MinHeight = 600;

    private Window? _window;

    /// <summary>Raised when the window is maximised, restored or minimised, so the titlebar can swap its icon.</summary>
    public event Action? StateChanged;

    public bool IsMaximized => OnUi(() => _window?.WindowState == WindowState.Maximized);

    public void Attach(Window window)
    {
        _window = window;
        window.StateChanged += (_, _) => StateChanged?.Invoke();
    }

    public void Minimize() => OnUi(() => SetState(WindowState.Minimized));

    public void ToggleMaximize() =>
        OnUi(() => SetState(_window?.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized));

    public void Close() => OnUi(() => _window?.Close());

    /// <summary>
    /// Hands the pointer to Windows' own move loop. Blazor delivers the titlebar's pointerdown a moment after the
    /// physical press, so the loop starts only if the left button is still down — a quick click that has already been
    /// released is a click, not a drag, and <see cref="Window.DragMove"/> would throw on it.
    /// </summary>
    public void BeginDrag() => OnUi(() =>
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
            logger.LogDebug(ex, "Drag not started: the button was released first");
        }
    });

    /// <summary>
    /// §3.3's last step: the main window opens where the user left it (§10's window-bounds setting). The first time,
    /// and whenever that place is on no connected monitor any more (a display unplugged since), it opens centred on
    /// the primary monitor at the default size, shrunk to fit if that monitor is smaller.
    /// </summary>
    public static void RestoreBounds(Window window, LocalSettingsStore settings)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        var saved = WindowBounds.Parse(settings.Get(LocalSettingsCatalog.WindowBoundsKey));
        if (saved is { IsUsable: true } bounds && Displays.IsOnAMonitor(bounds))
        {
            window.Left = bounds.X;
            window.Top = bounds.Y;
            window.Width = bounds.Width;
            window.Height = bounds.Height;
            return;
        }

        var place = Displays.CentredIn(Displays.PrimaryWorkArea, new Size(MainWidth, MainHeight));
        window.Left = place.X;
        window.Top = place.Y;
        window.Width = place.Width;
        window.Height = place.Height;
    }

    /// <summary>
    /// Saves where the window ended up — its restored size when maximised, since that is the size to come back to.
    /// Read while the window still exists (from <c>Closing</c>): a closed window reports nothing useful.
    /// </summary>
    public async Task SaveBoundsAsync(Window window, LocalSettingsStore settings)
    {
        var rect = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.Width, window.Height)
            : window.RestoreBounds;

        var bounds = new WindowBounds((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
        if (!bounds.IsUsable)
        {
            logger.LogDebug("Not saving unusable window bounds {Bounds}", bounds);
            return;
        }

        try
        {
            await settings.SetAsync(LocalSettingsCatalog.WindowBoundsKey, bounds.ToString());
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't save the window position");
        }
    }

    private void SetState(WindowState state)
    {
        if (_window is not null)
        {
            _window.WindowState = state;
        }
    }

    // Blazor's renderer already runs on the WPF dispatcher, so these are direct calls in practice; the hop is for any
    // caller that is not (a pipe callback, a test).
    private void OnUi(Action action)
    {
        var dispatcher = _window?.Dispatcher ?? Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.Invoke(action);
        }
    }

    private T OnUi<T>(Func<T> read)
    {
        var dispatcher = _window?.Dispatcher ?? Application.Current?.Dispatcher;
        return dispatcher is null || dispatcher.CheckAccess() ? read() : dispatcher.Invoke(read);
    }
}

/// <summary>
/// The <c>x,y,width,height</c> string behind <see cref="LocalSettingsCatalog.WindowBoundsKey"/>, in WPF's
/// device-independent units.
/// </summary>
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
