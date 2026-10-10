using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using Auris.Nexus.Theming;

namespace Auris.Nexus.Hosting;

/// <summary>
/// The frame of a Nexus window with its own titlebar (docs/nexus/03-lifecycle.md §3.5): Windows 11 draws the rounded,
/// anti-aliased corners, the 1px border and the shadow, and the border takes the theme's <c>--window-edge</c> colour so the
/// window reads against a dark background the way the splash's page-drawn card does.
///
/// The glass frame must not be zero: with <c>GlassFrameThickness = 0</c> Windows drops its frame entirely and only clips
/// the corners — stair-stepped, with no border line. One pixel is enough to keep the frame; the page covers it.
/// </summary>
public static class WindowFrame
{
    // tokens.css's --window-edge in each theme. Duplicated here because Windows draws this border, not the page.
    private const uint LightBorder = 0xBCBCBC; // #bcbcbc, as COLORREF (0x00BBGGRR)
    private const uint DarkBorder = 0x2C2C2C;  // #2c2c2c

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    public static WindowChrome Chrome() => new()
    {
        CaptionHeight = 0, // the drag region is the Razor titlebar's, not a band of non-client area
        ResizeBorderThickness = new Thickness(6),
        GlassFrameThickness = new Thickness(1),
        UseAeroCaptionButtons = false,
    };

    /// <summary>Gives <paramref name="window"/> the frame, and keeps its border on the current theme's colour.</summary>
    public static void Apply(Window window, ThemeService theme)
    {
        WindowChrome.SetWindowChrome(window, Chrome());

        void Paint()
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            var corner = DwmwcpRound;
            DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));
            var color = theme.Resolved == "dark" ? DarkBorder : LightBorder;
            DwmSetWindowAttribute(handle, DwmwaBorderColor, ref color, sizeof(uint));
        }

        void OnThemeChanged() => window.Dispatcher.BeginInvoke(() =>
        {
            Paint();

            // Windows takes the new colour but keeps showing the old border until the frame is next drawn (a resize,
            // a maximise); asking for a frame recalculation redraws it now, moving and resizing nothing.
            var handle = new WindowInteropHelper(window).Handle;
            if (handle != IntPtr.Zero)
            {
                SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, SwpFrameChanged | SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate);
            }
        });

        // A maximised window with custom chrome is sized past the work area by its frame on every side; a margin of
        // exactly that overhang on the content keeps the page's edges on screen and the titlebar centred. Measured on
        // SizeChanged too: StateChanged arrives while the window still has its previous size. A margin on the content,
        // not Window.Padding, which the default Window template never applies.
        void Fit()
        {
            if (window.Content is FrameworkElement content)
            {
                content.Margin = window.WindowState == WindowState.Maximized ? Displays.MaximisedOverhang(window) : new Thickness(0);
            }
        }

        window.StateChanged += (_, _) => Fit();
        window.SizeChanged += (_, _) => Fit();
        window.SourceInitialized += (_, _) => Paint();
        theme.Changed += OnThemeChanged;
        window.Closed += (_, _) => theme.Changed -= OnThemeChanged;
    }

    /// <summary>
    /// Hands the pointer to Windows' own move loop, as a press on a native caption does: Snap, and a maximised window
    /// restoring under the pointer as it is dragged. Not <see cref="Window.DragMove"/>, which does nothing unless the
    /// window is in its normal state. Blazor delivers a press a moment after the physical one, so the loop starts only
    /// if the left button is still down — a quick click already released is a click, not a drag.
    /// </summary>
    public static void BeginCaptionDrag(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || System.Windows.Input.Mouse.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
        {
            return;
        }

        // The press belongs to WebView2's child window; the caption press must come from no captured window at all.
        ReleaseCapture();
        SendMessage(handle, WmNcLButtonDown, HtCaption, IntPtr.Zero);
    }

    /// <summary>Maximises a normal window, restores a maximised one — the caption double-click and the maximise button.</summary>
    public static void ToggleMaximize(Window window) =>
        window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private const int WmNcLButtonDown = 0x00A1;
    private static readonly IntPtr HtCaption = 2;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    // Both attributes need Windows 11; on Windows 10 the call fails harmlessly and the window keeps its square frame.
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref uint value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
