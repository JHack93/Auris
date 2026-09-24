using System.Runtime.InteropServices;

namespace Auris.WindowSpike.PhotinoHost;

/// <summary>Windows 11's per-window corner preference — splash strategy 3.</summary>
internal static partial class Dwm
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static int RoundCorners(IntPtr hwnd)
    {
        var preference = DwmwcpRound;
        return DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));
    }
}
