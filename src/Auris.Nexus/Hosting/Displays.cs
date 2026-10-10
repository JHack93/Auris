using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Which monitors exist, for putting a remembered window back (docs/nexus/03-lifecycle.md §3.3, docs/nexus/07-release-variants.md §7.3). A saved place
/// counts only if it lands on a monitor that is still connected — not merely inside the box around all of them, which
/// on a setup of monitors of different sizes includes gaps no monitor shows. A place that fails goes to a fixed
/// fallback: the main window to the primary monitor, the undocked trace window to the monitor the main window is on.
///
/// Win32 works in physical pixels and WPF in device-independent units; saved bounds are WPF's, converted at the
/// system DPI — the scale WPF itself uses for a window's position before it is shown.
/// </summary>
internal static class Displays
{
    /// <summary>How much of the window's top must be on a monitor: enough to grab it by its titlebar and move it back.</summary>
    private const int GrabHeight = 40;

    /// <summary>True when the top strip of <paramref name="bounds"/> — where it is dragged from — is on a connected monitor.</summary>
    public static bool IsOnAMonitor(WindowBounds bounds)
    {
        var scale = SystemScale();
        var strip = new RECT
        {
            Left = (int)(bounds.X * scale),
            Top = (int)(bounds.Y * scale),
            Right = (int)((bounds.X + bounds.Width) * scale),
            Bottom = (int)((bounds.Y + Math.Min(GrabHeight, bounds.Height)) * scale),
        };

        return MonitorFromRect(ref strip, MonitorDefaultToNull) != IntPtr.Zero;
    }

    /// <summary>The primary monitor's work area (the taskbar left out), in WPF units.</summary>
    public static Rect PrimaryWorkArea => SystemParameters.WorkArea;

    /// <summary>The work area of the monitor showing most of <paramref name="window"/>, in WPF units.</summary>
    public static Rect WorkAreaOf(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (handle == IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(handle, MonitorDefaultToNearest), ref info))
        {
            return PrimaryWorkArea;
        }

        var scale = SystemScale();
        var work = info.Work;
        return new Rect(work.Left / scale, work.Top / scale, (work.Right - work.Left) / scale, (work.Bottom - work.Top) / scale);
    }

    /// <summary>
    /// How far a maximised <paramref name="window"/> reaches past its monitor's work area on each side, in WPF units.
    /// Windows sizes a maximised window past the work area by its whole frame — resize border plus padded border —
    /// which <see cref="SystemParameters.WindowResizeBorderThickness"/> undercounts (it leaves the padded border out),
    /// so the overhang is measured from the window itself rather than computed.
    /// </summary>
    public static Thickness MaximisedOverhang(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect)
            || !GetMonitorInfo(MonitorFromWindow(handle, MonitorDefaultToNearest), ref info))
        {
            return SystemParameters.WindowResizeBorderThickness;
        }

        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX;
        var work = info.Work;
        return new Thickness(
            Math.Max(0, work.Left - rect.Left) / scale,
            Math.Max(0, work.Top - rect.Top) / scale,
            Math.Max(0, rect.Right - work.Right) / scale,
            Math.Max(0, rect.Bottom - work.Bottom) / scale);
    }

    /// <summary>A window of <paramref name="size"/> centred in <paramref name="area"/>, shrunk first if it does not fit.</summary>
    public static Rect CentredIn(Rect area, Size size)
    {
        var width = Math.Min(size.Width, area.Width);
        var height = Math.Min(size.Height, area.Height);
        return new Rect(area.Left + ((area.Width - width) / 2), area.Top + ((area.Height - height) / 2), width, height);
    }

    private static double SystemScale() => GetDpiForSystem() / 96.0;

    private const uint MonitorDefaultToNull = 0;
    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out RECT rect);
}
