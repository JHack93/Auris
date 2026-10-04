namespace Auris.Contracts.Firmware;

/// <summary>
/// The Pod's flash map as Service needs it to update firmware — a contract with every Pod in the field, mirrored from
/// <c>src/Auris.Pod/src/storage/flash_layout.h</c> and <c>src/Auris.Pod/pt.json</c> (docs/pod/09-runtime-tunables.md §9.3,
/// docs/pod/10-firmware-update.md §10.4). Addresses are XIP addresses, which is how the boot ROM's loader takes them: it maps flash one to one.
/// </summary>
public static class PodFlashLayout
{
    public const uint XipBase = 0x1000_0000;
    public const uint SectorSize = 4096;

    public const uint PartitionTableOffset = 0x00_0000;
    public const uint PartitionTableBytes = 0x00_2000;

    public const uint SlotAOffset = 0x00_2000;
    public const uint SlotBOffset = 0x20_0000;
    public const uint SlotBytes = 0x1F_E000;

    /// <summary>The regions the loader must never be told to touch (docs/service/23-pod-firmware-update.md §23.3): the blob region and the settings journal.</summary>
    public const uint ProtectedStart = 0x80_0000;

    public static uint SlotOffset(int slot) => slot switch
    {
        0 => SlotAOffset,
        1 => SlotBOffset,
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, "A Pod has slots 0 (A) and 1 (B)."),
    };

    public static string SlotName(int slot) => slot == 0 ? "A" : "B";
}
