using Auris.Contracts.Firmware;

namespace Auris.Service.Firmware;

/// <summary>Progress of one write, for the <c>firmware-update-changed</c> event: verifying follows writing.</summary>
public readonly record struct WriteProgress(bool Verifying, int Percent);

/// <summary>
/// Puts a checked image into a Pod's flash through its loader, under the writer rules of
/// docs/service/23-pod-firmware-update.md §23.3, and starts it as a trial. Every rule the loader does not enforce is enforced here:
/// <list type="bullet">
/// <item>Only the planned slot is written — never the running one, the settings or the blob region — and only the
/// sectors the image occupies; never a whole-chip erase.</item>
/// <item>The slot's first sector, which holds the IMAGE_DEF that makes it bootable at all, is erased first and written
/// last, so an interruption anywhere leaves no bootable half image: the boot ROM comes up in the loader instead.</item>
/// <item>Everything is read back before the reboot; a mismatch stays in the loader and fails.</item>
/// </list>
/// </summary>
public sealed class SlotWriter(IPicoboot loader, ReadOnlyMemory<byte> partitionTable)
{
    /// <summary>The loader's commands take whole 256-byte pages; one sector per write keeps each command short.</summary>
    private const uint Chunk = PodFlashLayout.SectorSize;

    /// <summary>Reads the flash, plans with <see cref="SlotPlanner"/> and returns the plan without writing anything.</summary>
    public async Task<SlotPlan> PlanAsync(CancellationToken cancellationToken)
    {
        await loader.ExclusiveAccessAsync(cancellationToken);
        await loader.ExitXipAsync(cancellationToken);

        var start = await loader.ReadAsync(PodFlashLayout.XipBase, PicobinImage.SearchWindow, cancellationToken);
        var slotA = await loader.ReadAsync(PodFlashLayout.XipBase + PodFlashLayout.SlotAOffset, PicobinImage.SearchWindow, cancellationToken);
        var slotB = await loader.ReadAsync(PodFlashLayout.XipBase + PodFlashLayout.SlotBOffset, PicobinImage.SearchWindow, cancellationToken);
        var bootInfo = await loader.GetBootInfoAsync(cancellationToken);
        return SlotPlanner.Plan(start, slotA, slotB, bootInfo, partitionTable.Span);
    }

    /// <summary>Writes <paramref name="image"/> as <paramref name="plan"/> says, verifies it, and reboots into it as a trial.</summary>
    public async Task WriteAsync(SlotPlan plan, FirmwareImage image, IProgress<WriteProgress>? progress, CancellationToken cancellationToken)
    {
        var slotBase = PodFlashLayout.XipBase + PodFlashLayout.SlotOffset(plan.Slot);
        if (image.Bytes.Length > PodFlashLayout.SlotBytes)
        {
            throw new FirmwareImageException("The image does not fit one slot."); // FirmwareImage already refuses this
        }

        if (plan.WritePartitionTable)
        {
            // docs/pod/10-firmware-update.md §10.4, and FIRST: the table replaces the old single image's first 8 KB, which hold its IMAGE_DEF, so from
            // here on the old layout no longer boots and an interruption lands in the loader. Erasing anything of slot
            // A before this would damage the old image's body while its IMAGE_DEF still made it bootable — the half
            // image that left a Pod stuck until the button was pressed.
            await EraseAsync(PodFlashLayout.XipBase + PodFlashLayout.PartitionTableOffset, PodFlashLayout.PartitionTableBytes, cancellationToken);
            await ProgramAsync(PodFlashLayout.XipBase + PodFlashLayout.PartitionTableOffset, Pad(partitionTable), cancellationToken);
            await VerifyAsync(PodFlashLayout.XipBase + PodFlashLayout.PartitionTableOffset, Pad(partitionTable), cancellationToken);
        }

        // The image's first sector goes first: its erase makes the slot unbootable for the whole write.
        await EraseAsync(slotBase, PodFlashLayout.SectorSize, cancellationToken);

        var sectors = image.SectorCount;
        var steps = sectors * 2; // each sector written once and read back once
        var done = 0;
        void Step(bool verifying) => progress?.Report(new WriteProgress(verifying, ++done * 100 / steps));

        for (var sector = 1; sector < sectors; sector++)
        {
            var address = slotBase + (uint)sector * PodFlashLayout.SectorSize;
            await EraseAsync(address, PodFlashLayout.SectorSize, cancellationToken);
            await ProgramAsync(address, Sector(image, sector), cancellationToken);
            Step(verifying: false);
        }

        for (var sector = 1; sector < sectors; sector++)
        {
            await VerifyAsync(slotBase + (uint)sector * PodFlashLayout.SectorSize, Sector(image, sector), cancellationToken);
            Step(verifying: true);
        }

        // Last: the IMAGE_DEF. Only now does the slot become bootable.
        await ProgramAsync(slotBase, Sector(image, 0), cancellationToken);
        Step(verifying: false);
        await VerifyAsync(slotBase, Sector(image, 0), cancellationToken);
        Step(verifying: true);

        await loader.RebootAsync(PicobootReboot.TypeFlashUpdate, 100, slotBase, 0, cancellationToken);
    }

    /// <summary>
    /// The last line of defence for docs/service/23-pod-firmware-update.md §23.3's "never the settings or blob regions": whatever a plan says, nothing this
    /// class erases or writes may leave the image area below <see cref="PodFlashLayout.ProtectedStart"/>.
    /// </summary>
    private static void EnsureInImageArea(uint address, int length)
    {
        if (address < PodFlashLayout.XipBase || (ulong)address + (ulong)length > PodFlashLayout.XipBase + (ulong)PodFlashLayout.ProtectedStart)
        {
            throw new InvalidOperationException($"Refusing to write 0x{address:X8}+{length}: outside the Pod's image area.");
        }
    }

    private Task EraseAsync(uint address, uint size, CancellationToken cancellationToken)
    {
        EnsureInImageArea(address, (int)size);
        return loader.EraseAsync(address, size, cancellationToken);
    }

    private Task ProgramAsync(uint address, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        EnsureInImageArea(address, data.Length);
        return loader.WriteAsync(address, data, cancellationToken);
    }

    private async Task VerifyAsync(uint address, ReadOnlyMemory<byte> expected, CancellationToken cancellationToken)
    {
        for (var offset = 0u; offset < expected.Length; offset += Chunk)
        {
            var length = Math.Min(Chunk, (uint)expected.Length - offset);
            var actual = await loader.ReadAsync(address + offset, length, cancellationToken);
            if (!actual.AsSpan().SequenceEqual(expected.Span.Slice((int)offset, (int)length)))
            {
                throw new IOException($"Verification failed at 0x{address + offset:X8}: the flash does not hold what was written.");
            }
        }
    }

    private static ReadOnlyMemory<byte> Sector(FirmwareImage image, int sector) =>
        image.Bytes.AsMemory(sector * (int)PodFlashLayout.SectorSize, (int)PodFlashLayout.SectorSize);

    /// <summary>The table padded with 0xFF to a whole number of 256-byte pages, the loader's write unit.</summary>
    private static ReadOnlyMemory<byte> Pad(ReadOnlyMemory<byte> data)
    {
        var padded = new byte[(data.Length + 255) / 256 * 256];
        Array.Fill(padded, (byte)0xFF);
        data.CopyTo(padded);
        return padded;
    }
}
