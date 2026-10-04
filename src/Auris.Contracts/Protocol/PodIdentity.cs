namespace Auris.Contracts.Protocol;

/// <summary>
/// The hardware identity of an Auris Pod as seen before any control-channel traffic: USB descriptor facts for real
/// hardware, the equivalent preamble for the debug bridge (docs/service/09-debug-bridge.md §9, docs/service/16-pod-protocol.md §16.2).
/// </summary>
public readonly record struct PodIdentity(ushort VendorId, ushort ProductId, string Serial);

/// <summary>
/// The single check both Pod discovery sources call before surfacing a Pod (docs/service/09-debug-bridge.md §9): a device
/// whose identity fails it is never discovered at all.
/// </summary>
public static class PodIdentityPolicy
{
    // ------------------------------------------------------------------------
    // Real values (2026-09-17, docs/service/09-debug-bridge.md §9, docs/pod/02-usb-transport.md §2).
    // VendorId 0x1209 is the pid.codes shared, no-cost VID for open/hobbyist hardware.
    // ProductId 0x4155 was chosen freely under it (spells 'A'/'U' in ASCII) and confirmed
    // unassigned against pid.codes' public registry at the time of choosing — not yet
    // formally reserved via a PR to pid.codes (their own process only requires that before
    // public distribution, not for private/dev use). DeviceInterfaceGuid matches the
    // DeviceInterfaceGUIDs value Auris Pod's MS OS 2.0 descriptor publishes on its Control
    // interface (docs/root/05-interoperability.md §5.3, docs/pod/02-usb-transport.md §2.2).
    // ------------------------------------------------------------------------
    public const ushort VendorId = 0x1209;
    public const ushort ProductId = 0x4155;
    public static readonly Guid DeviceInterfaceGuid = new("c8ddaaa3-a0c3-4218-ba77-56904f1daaf7");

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
