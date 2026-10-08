using Auris.Contracts.Firmware;

namespace Auris.Service.Firmware;

/// <summary>
/// Tells whether a board in its loader holds an Auris image (docs/root/05-interoperability.md §5.8, docs/service/23-pod-firmware-update.md §23.4):
/// either slot with an executable <c>IMAGE_DEF</c> whose binary info says Auris. Read-only, and small: each slot's
/// first 4 KB, then only the pages the binary-info entries sit on — never a whole slot, which costs seconds through the loader.
/// </summary>
public static class PodImageProbe
{
    /// <summary>A bound on the pages read per slot, so a malformed table cannot keep the loader busy; Auris's images need a handful.</summary>
    public const int MaxPageReads = 64;

    /// <summary>The binary info of the first slot holding an Auris image, or null when neither does.</summary>
    public static async Task<PicobinImage.BinaryInfo?> ReadAsync(IPicoboot loader, CancellationToken cancellationToken)
    {
        await loader.ExitXipAsync(cancellationToken);
        for (var slot = 0; slot < 2; slot++)
        {
            var slotAddress = PodFlashLayout.XipBase + PodFlashLayout.SlotOffset(slot);
            var start = await loader.ReadAsync(slotAddress, PicobinImage.SearchWindow, cancellationToken);
            var imageDef = PicobinImage.ReadImageDef(start);
            if (!imageDef.Present || !imageDef.IsExecutable)
            {
                continue;
            }

            var image = PartialImage.Empty((int)PodFlashLayout.SlotBytes);
            image.Add(0, start);
            for (var reads = 0; reads <= MaxPageReads; reads++)
            {
                var scan = PicobinImage.ScanBinaryInfo(image);
                if (scan.MissingOffset is not { } missing)
                {
                    if (scan.Info is { IsAuris: true } info)
                    {
                        return info;
                    }

                    break;
                }

                if (reads == MaxPageReads)
                {
                    break;
                }

                image.Add(missing, await loader.ReadAsync(slotAddress + missing, PartialImage.PageSize, cancellationToken));
            }
        }

        return null;
    }
}
