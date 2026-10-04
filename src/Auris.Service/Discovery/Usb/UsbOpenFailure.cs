using System.ComponentModel;
using Windows.Win32.Foundation;

namespace Auris.Service.Discovery.Usb;

/// <summary>
/// Tells "another process holds this device" apart from a real open failure (docs/service/03-macro-architecture.md §3.2). WinUSB
/// grants one handle at a time, so a second opener gets <c>ERROR_ACCESS_DENIED</c> from <c>CreateFile</c> —
/// <c>ERROR_SHARING_VIOLATION</c> is accepted too, since it means the same thing through a different share mode. In
/// practice this is a development Service meeting a Pod the installed Service already owns.
/// </summary>
internal static class UsbOpenFailure
{
    public const string InUseReason = "in use by another process";

#if DEBUG
    // Only a developer build is ever the second opener of a Pod the installed Service owns, so only it names that as
    // the likely cause; any other build says what is known and no more.
    public const string InUseHint = "Probably the installed Auris Service — stop it to debug with the physical Pod, then re-enumerate.";
#else
    public const string InUseHint = "Free the device, then re-enumerate or reconnect it.";
#endif

    public static bool IsInUse(Exception exception) =>
        exception is Win32Exception { NativeErrorCode: var code }
        && (code == (int)WIN32_ERROR.ERROR_ACCESS_DENIED || code == (int)WIN32_ERROR.ERROR_SHARING_VIOLATION);
}
