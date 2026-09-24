using System.Windows;
using System.Windows.Interop;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Raises one callback when the user finishes moving or resizing a window — Windows' <c>WM_EXITSIZEMOVE</c>, sent
/// once at the end of the modal move/size loop (a drag, an edge resize, a Snap) — so where a window was left is saved
/// then, rather than on every pixel of the drag or only when the window closes.
/// </summary>
public static class MoveResizeWatcher
{
    private const int WmExitSizeMove = 0x0232;

    public static void OnMoveResizeEnded(Window window, Action callback)
    {
        void Hook()
        {
            var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
            source?.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool _) =>
            {
                if (message == WmExitSizeMove)
                {
                    callback();
                }

                return IntPtr.Zero;
            });
        }

        if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
        {
            Hook();
        }
        else
        {
            window.SourceInitialized += (_, _) => Hook();
        }
    }
}
