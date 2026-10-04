using System.Buffers.Binary;
using System.Text;

namespace Auris.Contracts.Firmware;

/// <summary>
/// Reads the two facts Service needs from the start of an RP2350 image (docs/service/23-pod-firmware-update.md §23.3, §23.5):
/// whether it carries an <c>IMAGE_DEF</c> at all — what makes a slot bootable — and whether that image is still
/// try-before-you-buy, i.e. never confirmed. And, from a whole image, the program version its build declared as
/// binary info (src/Auris.Pod/CMakeLists.txt, <c>pico_set_program_version</c>).
/// Layouts from pico-sdk's <c>boot/picobin.h</c> and <c>pico/binary_info</c>.
/// </summary>
public static class PicobinImage
{
    private const uint BlockMarkerStart = 0xffffded3;
    private const uint BlockMarkerEnd = 0xab123579;
    private const byte ItemImageType = 0x42;
    private const byte ItemLast = 0xff; // PICOBIN_BLOCK_ITEM_2BS_LAST
    private const ushort ImageTypeMask = 0x000f;
    private const ushort ImageTypeExe = 0x1;
    private const ushort TbybFlag = 0x8000;

    /// <summary>The boot ROM looks for an image's first block within its first 4 KB.</summary>
    public const int SearchWindow = 4096;

    private const uint BinaryInfoMarkerStart = 0x7188ebf2;
    private const uint BinaryInfoMarkerEnd = 0xe71aa390;
    private const ushort BinaryInfoTypeIdAndString = 6;
    private const ushort BinaryInfoTagRaspberryPi = 'R' | ('P' << 8);
    private const uint BinaryInfoIdProgramVersion = 0x11a9bc3a;

    /// <summary>What the start of a slot or image holds.</summary>
    public readonly record struct ImageDef(bool Present, bool IsExecutable, bool IsTbyb);

    /// <summary>
    /// Scans <paramref name="start"/> (the first bytes of a slot or image, up to <see cref="SearchWindow"/>) for a
    /// well-formed block carrying an IMAGE_TYPE item. Erased flash, a partition table or anything else reads as absent.
    /// </summary>
    public static ImageDef ReadImageDef(ReadOnlySpan<byte> start)
    {
        var window = start[..Math.Min(start.Length, SearchWindow)];
        for (var offset = 0; offset + 8 <= window.Length; offset += 4)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(window[offset..]) != BlockMarkerStart)
            {
                continue;
            }

            if (TryReadImageType(window, offset + 4, out var flags))
            {
                var executable = (flags & ImageTypeMask) == ImageTypeExe;
                return new ImageDef(true, executable, (flags & TbybFlag) != 0);
            }
        }

        return new ImageDef(false, false, false);
    }

    /// <summary>Walks one block's items; true when it is well formed and has an IMAGE_TYPE item.</summary>
    private static bool TryReadImageType(ReadOnlySpan<byte> window, int itemsStart, out ushort flags)
    {
        flags = 0;
        ushort? found = null;
        var offset = itemsStart;
        while (offset + 4 <= window.Length)
        {
            var type = window[offset];
            if (type == ItemLast)
            {
                // LAST item: 2-byte size (the words of every item before it), then the next-block offset, then the end marker.
                var endMarkerAt = offset + 8;
                if (endMarkerAt + 4 > window.Length
                    || BinaryPrimitives.ReadUInt32LittleEndian(window[endMarkerAt..]) != BlockMarkerEnd)
                {
                    return false;
                }

                if (found is { } value)
                {
                    flags = value;
                    return true;
                }

                return false;
            }

            // Bit 7 set: a 2-byte size; otherwise a 1-byte one. Sizes are in words and include the header word.
            var words = (type & 0x80) != 0 ? BinaryPrimitives.ReadUInt16LittleEndian(window[(offset + 1)..]) : window[offset + 1];
            if (words == 0)
            {
                return false;
            }

            if (type == ItemImageType)
            {
                found = BinaryPrimitives.ReadUInt16LittleEndian(window[(offset + 2)..]);
            }

            offset += words * 4;
        }

        return false;
    }

    /// <summary>
    /// The program version string declared as binary info in an image linked at <see cref="PodFlashLayout.XipBase"/>,
    /// or null when it has none. <paramref name="image"/> is the image from its first byte; pointers inside it are
    /// runtime addresses, and only the ones that land inside the image (constant data in flash) are followed.
    /// </summary>
    public static string? ReadProgramVersion(ReadOnlySpan<byte> image)
    {
        // pico/binary_info/defs.h promises the header within the binary's first 256 bytes, but on the RP2350 it follows
        // the vector table and the image metadata: 0x124 in Auris's own build (2026-10-03). So the same window as the
        // IMAGE_DEF search; both markers must match, so a stray word cannot pass for a header.
        for (var offset = 0; offset + 20 <= Math.Min(image.Length, SearchWindow); offset += 4)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(image[offset..]) != BinaryInfoMarkerStart
                || BinaryPrimitives.ReadUInt32LittleEndian(image[(offset + 16)..]) != BinaryInfoMarkerEnd)
            {
                continue;
            }

            var start = BinaryPrimitives.ReadUInt32LittleEndian(image[(offset + 4)..]);
            var end = BinaryPrimitives.ReadUInt32LittleEndian(image[(offset + 8)..]);
            for (var entry = start; entry + 4 <= end; entry += 4)
            {
                if (!TryAt(image, entry, 4, out var pointerAt))
                {
                    break;
                }

                var info = BinaryPrimitives.ReadUInt32LittleEndian(image[pointerAt..]);
                if (!TryAt(image, info, 12, out var infoAt))
                {
                    continue;
                }

                var type = BinaryPrimitives.ReadUInt16LittleEndian(image[infoAt..]);
                var tag = BinaryPrimitives.ReadUInt16LittleEndian(image[(infoAt + 2)..]);
                var id = BinaryPrimitives.ReadUInt32LittleEndian(image[(infoAt + 4)..]);
                if (type != BinaryInfoTypeIdAndString || tag != BinaryInfoTagRaspberryPi || id != BinaryInfoIdProgramVersion)
                {
                    continue;
                }

                var text = BinaryPrimitives.ReadUInt32LittleEndian(image[(infoAt + 8)..]);
                return TryAt(image, text, 1, out var textAt) ? ReadCString(image[textAt..]) : null;
            }

            return null;
        }

        return null;
    }

    private static bool TryAt(ReadOnlySpan<byte> image, uint address, int length, out int offset)
    {
        offset = 0;
        if (address < PodFlashLayout.XipBase)
        {
            return false;
        }

        var relative = address - PodFlashLayout.XipBase;
        if (relative > int.MaxValue || relative + (ulong)length > (ulong)image.Length)
        {
            return false;
        }

        offset = (int)relative;
        return true;
    }

    private static string ReadCString(ReadOnlySpan<byte> bytes)
    {
        var length = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(length < 0 ? bytes[..Math.Min(bytes.Length, 64)] : bytes[..length]);
    }
}
