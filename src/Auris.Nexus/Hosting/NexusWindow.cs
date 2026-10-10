using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Auris.Nexus.State;
using Auris.Nexus.Theming;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Hosting;

/// <summary>
/// The custom titlebar's other half (docs/nexus/03-lifecycle.md §3.5): with the caption hidden, minimise, maximise,
/// close and dragging are this app's controls, and a Razor component cannot reach the OS window on its own. Everything
/// the titlebar does to the main window goes through here.
///
/// Since the move to WPF (docs/nexus/02-stack.md §2) each of these is the window's own native operation, not an imitation of one: maximise
/// fills the work area and leaves the taskbar alone, and a drag is Windows' own move loop — Snap included — rather
/// than a stream of position deltas reported from JavaScript.
/// </summary>
public sealed class NexusWindow(ILogger<NexusWindow> logger)
{
    // Every window size set in code is at the default UI size and is multiplied by the size in use
    // (Theming/UiScale.cs), so a window still fits what it shows: the page inside it scales by the same factor.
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
    /// Hands the pointer to Windows' own move loop, as a press on a native caption does: Snap, and a maximised window
    /// restoring under the pointer as it is dragged. Not <see cref="Window.DragMove"/>, which does nothing unless the
    /// window is in its normal state. Blazor delivers the titlebar's press a moment after the physical one, so the loop
    /// starts only if the left button is still down — a quick click already released is a click, not a drag.
    /// </summary>
    public void BeginDrag() => OnUi(() =>
    {
        if (_window is null || Mouse.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var handle = new WindowInteropHelper(_window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        // The press belongs to WebView2's child window; the caption press must come from no captured window at all.
        ReleaseCapture();
        SendMessage(handle, WmNcLButtonDown, HtCaption, IntPtr.Zero);
        logger.LogTrace("Caption drag ended");
    });

    private const int WmNcLButtonDown = 0x00A1;
    private static readonly IntPtr HtCaption = 2;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    /// <summary><paramref name="width"/> × <paramref name="height"/> at the default UI size, scaled to <paramref name="scale"/>.</summary>
    public static Size Scaled(double width, double height, double scale) => new(Math.Round(width * scale), Math.Round(height * scale));

    /// <summary>
    /// Gives <paramref name="window"/> a minimum of <paramref name="width"/> × <paramref name="height"/> at the default
    /// UI size, scaled to the size in use and kept up with it while the window is open: a larger UI needs a larger
    /// window to fit, and a window below the new minimum grows to it. Never larger than the monitor's work area.
    /// </summary>
    public static void KeepMinimum(Window window, ThemeService theme, double width, double height)
    {
        void Apply()
        {
            var minimum = Scaled(width, height, theme.Scale);
            var area = Displays.WorkAreaOf(window);
            window.MinWidth = Math.Min(minimum.Width, area.Width);
            window.MinHeight = Math.Min(minimum.Height, area.Height);
        }

        void OnScaleChanged() => window.Dispatcher.InvokeAsync(Apply);

        Apply();
        theme.ScaleChanged += OnScaleChanged;
        window.Closed += (_, _) => theme.ScaleChanged -= OnScaleChanged;
    }

    /// <summary>
    /// docs/nexus/03-lifecycle.md §3.3's last step: the main window opens where the user left it, maximised again if it was closed maximised
    /// (with its normal bounds behind it to restore to). The first time, and whenever that place is on no connected
    /// monitor any more (a display unplugged since), it opens centred on the primary monitor at the default size for
    /// the UI size in use, shrunk to fit if that monitor is smaller.
    /// </summary>
    public static void RestoreBounds(Window window, UiStateStore store, double scale)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        var saved = store.Current;
        if (saved.MainWindow is { IsUsable: true } bounds && Displays.IsOnAMonitor(bounds))
        {
            window.Left = bounds.X;
            window.Top = bounds.Y;
            window.Width = bounds.Width;
            window.Height = bounds.Height;
        }
        else
        {
            var place = Displays.CentredIn(Displays.PrimaryWorkArea, Scaled(MainWidth, MainHeight, scale));            window.Left = place.X;
            window.Top = place.Y;
            window.Width = place.Width;
            window.Height = place.Height;
        }

        if (saved.MainWindowMaximized)
        {
            window.WindowState = WindowState.Maximized;
        }
    }

    /// <summary>
    /// Saves where the window is now — its normal bounds whatever its state, since those are what a restore comes back
    /// to, and whether it is maximised. A minimised window keeps the maximised flag it had: minimising is not a choice
    /// about how it should reopen. Called at the end of each move or resize, on maximise/restore, and from
    /// <c>Closing</c>, while the window still exists — a closed window reports nothing useful.
    /// </summary>
    public Task SaveBoundsAsync(Window window, UiStateStore store)
    {
        var rect = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.Width, window.Height)
            : window.RestoreBounds;

        var bounds = new WindowBounds((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
        if (!bounds.IsUsable)
        {
            logger.LogDebug("Not saving unusable window bounds {Bounds}", bounds);
            return Task.CompletedTask;
        }

        return store.UpdateAsync(state => state with
        {
            MainWindow = bounds,
            MainWindowMaximized = window.WindowState switch
            {
                WindowState.Maximized => true,
                WindowState.Normal => false,
                _ => state.MainWindowMaximized,
            },
        });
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

/// <summary>A window's position and size as remembered in <c>ui-state.json</c>, in WPF's device-independent units.</summary>
public readonly record struct WindowBounds(int X, int Y, int Width, int Height)
{
    /// <summary>
    /// Large enough to be the main window at the smallest UI size — a smaller saved size is a broken file, not a
    /// choice. One saved at a smaller UI size than the one in use is usable: the window's minimum grows it.
    /// </summary>
    [JsonIgnore]
    public bool IsUsable =>
        Width >= Math.Round(NexusWindow.MinWidth * UiScale.Smallest) && Height >= Math.Round(NexusWindow.MinHeight * UiScale.Smallest);
}
