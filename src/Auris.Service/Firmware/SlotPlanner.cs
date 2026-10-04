using Auris.Contracts.Firmware;

namespace Auris.Service.Firmware;

/// <summary>What an update writes, decided from the Pod's flash alone (docs/service/23-pod-firmware-update.md §23.3).</summary>
/// <param name="Slot">0 (A) or 1 (B).</param>
/// <param name="WritePartitionTable">The Pod is still on the single-image layout: the one-time move to slots (docs/pod/10-firmware-update.md §10.4).</param>
public readonly record struct SlotPlan(int Slot, bool WritePartitionTable, string Reason);

public static class SlotPlanner
{
    /// <summary>
    /// The docs/service/23-pod-firmware-update.md §23.3 rules, in order. <paramref name="partitionTable"/> is the start of flash (at least the table's own
    /// length), <paramref name="slotA"/>/<paramref name="slotB"/> the first sector of each slot.
    /// </summary>
    /// <exception cref="FirmwareImageException">The Pod's flash is in a state the rules cannot place an image into safely.</exception>
    public static SlotPlan Plan(
        ReadOnlySpan<byte> partitionTable,
        ReadOnlySpan<byte> slotA,
        ReadOnlySpan<byte> slotB,
        LoaderBootInfo bootInfo,
        ReadOnlySpan<byte> expectedPartitionTable)
    {
        if (!partitionTable[..Math.Min(partitionTable.Length, expectedPartitionTable.Length)].SequenceEqual(expectedPartitionTable))
        {
            if (PicobinImage.ReadImageDef(partitionTable).Present || IsErased(partitionTable[..expectedPartitionTable.Length]))
            {
                // An image at 0x0 (the single-image layout, every Pod up to 0.5.0) or nothing at all.
                return new SlotPlan(0, true, "single-image layout: moving to slots, image into slot A");
            }

            throw new FirmwareImageException(
                "The Pod's flash starts with something that is neither an image nor the Auris partition table; refusing to write.");
        }

        var a = PicobinImage.ReadImageDef(slotA);
        var b = PicobinImage.ReadImageDef(slotB);

        // 1. An unconfirmed image is the inactive slot whatever booted last: entered straight from a trial, the
        //    last-booted slot IS the trial one, and the only good image is in the other.
        if (a.IsTbyb && !b.IsTbyb)
        {
            return new SlotPlan(0, false, "slot A holds an unconfirmed image");
        }

        if (b.IsTbyb && !a.IsTbyb)
        {
            return new SlotPlan(1, false, "slot B holds an unconfirmed image");
        }

        // 2. An empty slot: the other one is the running image, or there is none.
        if (!a.Present)
        {
            return new SlotPlan(0, false, b.Present ? "slot A is empty" : "both slots are empty");
        }

        if (!b.Present)
        {
            return new SlotPlan(1, false, "slot B is empty");
        }

        // 3. Both hold an image, alike: the one that did not boot last. The boot ROM erases the other slot only on a
        //    version downgrade, so this is the normal case after any confirmed update (docs/pod/10-firmware-update.md §10.5).
        return bootInfo.LastBootedPartition switch
        {
            0 => new SlotPlan(1, false, "slot A booted last"),
            1 => new SlotPlan(0, false, "slot B booted last"),
            _ => throw new FirmwareImageException(
                "Both slots hold an image and the loader cannot say which one runs; refusing to guess."),
        };
    }

    private static bool IsErased(ReadOnlySpan<byte> bytes) => bytes.IndexOfAnyExcept((byte)0xFF) < 0;
}
