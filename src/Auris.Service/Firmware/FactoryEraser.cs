using Auris.Contracts.Firmware;

namespace Auris.Service.Firmware;

/// <summary>
/// The erase half of a Pod setup (docs/root/05-interoperability.md §5.8): returns a board's whole flash to factory state,
/// erased, before <see cref="SlotWriter"/> installs onto it. It is the one writer allowed past
/// <see cref="PodFlashLayout.ProtectedStart"/> — settings and blob region included — which is why it is its own class
/// and the update path's guards stay as they are (docs/service/23-pod-firmware-update.md §23.4).
/// <list type="bullet">
/// <item>Bootability goes first: the partition table and slot A's first sector — everything the boot ROM could start
/// from — are erased before anything else, so an interruption from then on leaves a board that comes up in the loader.</item>
/// <item>The loader erases at ~12 s/MB but reads at ~2.3 s/MB (measured on the Pod), so each block is read and only its
/// sectors that are not blank are erased. The result is the same erased flash.</item>
/// <item>One erase command never spans more than a block, keeping it inside WinUSB's 10 s transfer timeout.</item>
/// </list>
/// </summary>
public sealed class FactoryEraser(IPicoboot loader, long flashBytes, uint blockBytes)
{
    /// <summary>The partition table and slot A's first sector, which holds its IMAGE_DEF: one contiguous range at 0x0.</summary>
    private const uint BootableBytes = PodFlashLayout.SlotAOffset + PodFlashLayout.SectorSize;

    /// <summary>Erases the whole flash. Reports 0–100 as blocks are done.</summary>
    public async Task EraseAsync(IProgress<int>? progress, CancellationToken cancellationToken)
    {
        if (blockBytes == 0 || blockBytes % PodFlashLayout.SectorSize != 0)
        {
            throw new ArgumentException($"The erase block must be a whole number of {PodFlashLayout.SectorSize}-byte sectors.", nameof(blockBytes));
        }

        if (flashBytes < BootableBytes || flashBytes % PodFlashLayout.SectorSize != 0 || flashBytes > uint.MaxValue - PodFlashLayout.XipBase)
        {
            throw new ArgumentException($"Unusable flash size {flashBytes}.", nameof(flashBytes));
        }

        await loader.ExclusiveAccessAsync(cancellationToken);
        await loader.ExitXipAsync(cancellationToken);

        await loader.EraseAsync(PodFlashLayout.XipBase, BootableBytes, cancellationToken);

        var blocks = (int)((flashBytes + blockBytes - 1) / blockBytes);
        for (var block = 0; block < blocks; block++)
        {
            var start = (uint)block * blockBytes;
            var length = (uint)Math.Min(blockBytes, flashBytes - start);
            await EraseDirtySectorsAsync(PodFlashLayout.XipBase + start, length, cancellationToken);
            progress?.Report((block + 1) * 100 / blocks);
        }
    }

    /// <summary>Reads one block and erases each run of consecutive sectors in it that are not blank, one command per run.</summary>
    private async Task EraseDirtySectorsAsync(uint address, uint length, CancellationToken cancellationToken)
    {
        var data = await loader.ReadAsync(address, length, cancellationToken);
        var sectors = (int)(length / PodFlashLayout.SectorSize);
        var runStart = -1;
        for (var sector = 0; sector <= sectors; sector++)
        {
            var dirty = sector < sectors && !IsBlank(data.AsSpan(sector * (int)PodFlashLayout.SectorSize, (int)PodFlashLayout.SectorSize));
            if (dirty && runStart < 0)
            {
                runStart = sector;
            }
            else if (!dirty && runStart >= 0)
            {
                await loader.EraseAsync(
                    address + (uint)runStart * PodFlashLayout.SectorSize,
                    (uint)(sector - runStart) * PodFlashLayout.SectorSize,
                    cancellationToken);
                runStart = -1;
            }
        }
    }

    private static bool IsBlank(ReadOnlySpan<byte> sector) => !sector.ContainsAnyExcept((byte)0xFF);
}
