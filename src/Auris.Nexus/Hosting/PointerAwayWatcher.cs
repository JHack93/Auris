using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.AspNetCore.Components.WebView.Wpf;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Collapses the nav rail when the pointer leaves the window from it. WebView2 does not reliably tell the page that the
/// pointer left the window — not when it leaves across the resize border, and not at all when it moves fast — so the
/// rail's CSS hover would stay on. While the rail is expanded, and only then, the page says so (<c>rail-open</c> /
/// <c>rail-closed</c>) and this checks at 20 Hz which window is under the cursor; once it is not this one, the page is told
/// (<c>aurisPointer.away()</c>) and the check stops. Leaving the rail into the page itself needs none of this: the CSS
/// hover ends on its own.
///
/// A timer, which root CLAUDE.md §4.1 otherwise rules out: it is the one sanctioned exception, for a UI hover state,
/// bounded to the moments the rail is open (user, 2026-09-29). A low-level mouse hook was the event-driven alternative
/// and was rejected: it would run on every mouse event (up to 1 kHz) and, if Nexus stalled, stall the pointer system-wide.
/// </summary>
public static class PointerAwayWatcher
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(50);

    public static void Attach(Window window, BlazorWebView view)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Input, window.Dispatcher) { Interval = CheckInterval };

        timer.Tick += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero || !GetCursorPos(out var cursor))
            {
                return;
            }

            // The window actually under the cursor, not the rectangle: another window brought over the rail (Alt+Tab
            // with the pointer resting on it) counts as outside. WebView2's own window is a child of this one.
            var under = WindowFromPoint(cursor);
            if (under == IntPtr.Zero || GetAncestor(under, GaRoot) != handle)
            {
                timer.Stop();
                _ = view.WebView?.CoreWebView2?.ExecuteScriptAsync("window.aurisPointer && window.aurisPointer.away()");
            }
        };

        view.BlazorWebViewInitialized += (_, e) =>
            e.WebView.CoreWebView2.WebMessageReceived += (_, m) =>
            {
                switch (m.TryGetWebMessageAsString())
                {
                    case "rail-open":
                        timer.Start();
                        break;
                    case "rail-closed":
                        timer.Stop();
                        break;
                }
            };

        window.Closed += (_, _) => timer.Stop();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    private const uint GaRoot = 2;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);
}
