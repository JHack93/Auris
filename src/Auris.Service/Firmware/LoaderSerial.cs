namespace Auris.Service.Firmware;

/// <summary>
/// The Pod serial a boot ROM loader reports, from its device instance IDs (docs/service/23-pod-firmware-update.md §23.2). The
/// loader keeps the Pod's own USB serial (the chip's unique ID). Entered by the firmware it is a single-interface device,
/// <c>USB\VID_2E8A&amp;PID_000F\&lt;serial&gt;</c>; entered by the button it is composite, its PICOBOOT interface is
/// <c>USB\VID_2E8A&amp;PID_000F&amp;MI_01\&lt;instance&gt;</c>, and the serial is on the parent device.
/// </summary>
public static class LoaderSerial
{
    /// <summary>The device interface class the boot ROM's PICOBOOT interface declares in its MS OS descriptors.</summary>
    public static readonly Guid InterfaceGuid = new("bc7398c1-73cd-4cb7-98b8-913a8fca7bf6");

    private const string LoaderDevicePrefix = @"USB\VID_2E8A&PID_000F";

    /// <summary>True when the PICOBOOT interface belongs to a composite device — a loader with its drive enabled.</summary>
    public static bool IsComposite(string interfaceInstanceId) =>
        interfaceInstanceId.Contains("&MI_", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The serial, given the instance ID of the PICOBOOT interface's device and — for a composite loader — of its parent.
    /// Null when the IDs do not describe an RP2350 loader.
    /// </summary>
    public static string? FromInstanceIds(string interfaceInstanceId, string? parentInstanceId)
    {
        var device = IsComposite(interfaceInstanceId) ? parentInstanceId : interfaceInstanceId;
        if (device is null || !device.StartsWith(LoaderDevicePrefix + @"\", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var serial = device[(LoaderDevicePrefix.Length + 1)..];

        // A serial never contains '&' (docs/service/17-audio-endpoint-identity.md §17.3); an instance ID Windows made up does.
        return serial.Length == 0 || serial.Contains('&') || serial.Contains('\\') ? null : serial;
    }
}
