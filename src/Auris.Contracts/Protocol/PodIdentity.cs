namespace Auris.Contracts.Protocol;

/// <summary>
/// The hardware identity of an Auris Pod as seen before any control-channel traffic: USB descriptor facts for real
/// hardware, the equivalent preamble for the debug bridge (src/Auris.Service/CLAUDE.md §9, §16.2).
/// </summary>
public readonly record struct PodIdentity(ushort VendorId, ushort ProductId, string Serial);

/// <summary>
/// The single check both Pod discovery sources call before surfacing a Pod (src/Auris.Service/CLAUDE.md §9): a device
/// whose identity fails it is never discovered at all.
/// </summary>
public static class PodIdentityPolicy
{
    // ------------------------------------------------------------------------
    // PLACEHOLDER VALUES — NOT DECIDED (docs/clipboard/winusb-backend.md).
    // 0x1209:0x0001 is the pid.codes "Test PID", reserved for private testing,
    // so it cannot collide with a real product while the real VID/PID choice
    // is still open. The interface GUID must match the DeviceInterfaceGUIDs
    // value Auris Pod's MS OS 2.0 descriptor will publish (root §5.3) — also a
    // placeholder until src/Auris.Pod/CLAUDE.md fixes it.
    // ------------------------------------------------------------------------
    public const ushort VendorId = 0x1209;
    public const ushort ProductId = 0x0001;
    public static readonly Guid DeviceInterfaceGuid = new("6f1a3c52-0b8e-4d7a-9c41-2e5d8b7a90f3");

    /// <summary>USB string descriptors hold at most 126 UTF-16 code units.</summary>
    public const int MaxSerialLength = 126;

    public static bool IsAurisPod(in PodIdentity identity, out string? rejection)
    {
        if (identity.VendorId != VendorId || identity.ProductId != ProductId)
        {
            rejection = $"not an Auris Pod (VID 0x{identity.VendorId:X4}, PID 0x{identity.ProductId:X4})";
            return false;
        }

        if (!IsValidSerial(identity.Serial))
        {
            rejection = "missing or invalid serial number";
            return false;
        }

        rejection = null;
        return true;
    }

    /// <summary>The serial is the Device Registry key and a pipe command argument: non-empty, bounded, no control characters.</summary>
    public static bool IsValidSerial(string? serial) =>
        !string.IsNullOrEmpty(serial)
        && serial.Length <= MaxSerialLength
        && !serial.AsSpan().ContainsAnyInRange('\0', '\x1F')
        && !serial.Contains('\x7F');
}
