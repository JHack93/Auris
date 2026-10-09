using System.Buffers.Binary;
using System.Text;
using Auris.Contracts.Protocol;

namespace Auris.Contracts.Firmware;

/// <summary>
/// Reads the two facts Service needs from the start of an RP2350 image (docs/service/23-pod-firmware-update.md §23.3, §23.5):
/// whether it carries an <c>IMAGE_DEF</c> at all — what makes a slot bootable — and whether that image is still
/// try-before-you-buy, i.e. never confirmed. And, from the image's binary info, the program version its build declared
/// (src/Auris.Pod/CMakeLists.txt, <c>pico_set_program_version</c>) and whether it is an Auris image at all
/// (docs/root/05-interoperability.md §5.8, docs/pod/10-firmware-update.md §10.8).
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
    private const ushort BinaryInfoTypeIdAndInt = 5;
    private const ushort BinaryInfoTypeIdAndString = 6;
    private const ushort BinaryInfoTagRaspberryPi = 'R' | ('P' << 8);
    private const uint BinaryInfoIdProgramName = 0x02031c86;
    private const uint BinaryInfoIdProgramVersion = 0x11a9bc3a;

    /// <summary>Auris's own binary-info tag and the entry carrying the Pod's USB VID/PID (src/Auris.Pod/src/usb_descriptors.h).</summary>
    private const ushort BinaryInfoTagAuris = 'A' | ('U' << 8);
    private const uint BinaryInfoIdAurisUsbId = 0x5f0b2c71;

    /// <summary>The entry carrying the image's <see cref="PodBuildType"/> under the same tag (src/Auris.Pod/src/usb_descriptors.h).</summary>
    private const uint BinaryInfoIdAurisBuildType = 0x3c7e91a4;

    /// <summary>The Pod's VID/PID as the image declares it, VID in the high half (docs/pod/10-firmware-update.md §10.8).</summary>
    public const uint AurisUsbId = 0x1209_4155;

    /// <summary>The program name pico-sdk gives every Auris image (the build target's), the fallback for images before the USB ID entry.</summary>
    public const string AurisProgramName = "auris_pod";

    /// <summary>A binary-info string is read up to this many bytes; Auris's are far shorter.</summary>
    private const int MaxStringBytes = 64;

    /// <summary>What the start of a slot or image holds.</summary>
    public readonly record struct ImageDef(bool Present, bool IsExecutable, bool IsTbyb);

    /// <summary>The binary-info entries Auris reads; each is null when the image does not declare it.</summary>
    public readonly record struct BinaryInfo(string? ProgramName, string? ProgramVersion, uint? UsbId, uint? BuildTypeId = null)
    {
        /// <summary>An Auris image: it declares the Pod's USB ID, or — before that entry existed (0.6.0 on) — Auris's program name.</summary>
        public bool IsAuris => UsbId == AurisUsbId || ProgramName == AurisProgramName;

        /// <summary>
        /// The image's build. One that declares none (up to 0.7.0), or a value this code does not know, is Release: what
        /// reads it gates developer features, so the unknown side is the one without them (docs/root/05-interoperability.md §5.7).
        /// </summary>
        public PodBuildType BuildType => PodBuildTypes.FromWire(BuildTypeId);
    }

    /// <summary>
    /// The outcome of <see cref="ScanBinaryInfo"/>: the entries found, or, for a <see cref="PartialImage"/>, the offset of a
    /// page still to be read before the scan can finish. Neither set means the image has no binary info.
    /// </summary>
    public readonly record struct BinaryInfoScan(BinaryInfo? Info, uint? MissingOffset);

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

    /// <summary>The program version string declared as binary info in a whole image, or null when it has none.</summary>
    public static string? ReadProgramVersion(ReadOnlyMemory<byte> image) =>
        ScanBinaryInfo(PartialImage.Whole(image)).Info?.ProgramVersion;

    /// <summary>
    /// Reads the binary-info entries Auris needs from an image linked at <see cref="PodFlashLayout.XipBase"/>. Pointers
    /// inside it are runtime addresses, and only the ones that land inside the image (constant data in flash) are
    /// followed. A whole image always finishes the scan; a partial one may first ask for a page (<see cref="BinaryInfoScan.MissingOffset"/>):
    /// the caller adds it and scans again, so a loader is asked only for the few pages the entries actually sit on.
    /// </summary>
    public static BinaryInfoScan ScanBinaryInfo(PartialImage image)
    {
        // pico/binary_info/defs.h promises the header within the binary's first 256 bytes, but on the RP2350 it follows
        // the vector table and the image metadata: 0x124 in Auris's own build (2026-10-03). So the same window as the
        // IMAGE_DEF search; both markers must match, so a stray word cannot pass for a header.
        var window = Math.Min(image.Length, SearchWindow);
        switch (image.TryRead(0, window, out var start))
        {
            case PartialImage.Read.Missing:
                return new BinaryInfoScan(null, image.FirstMissingPage(0, window));
            case PartialImage.Read.OutOfImage:
                return default;
        }

        for (var offset = 0; offset + 20 <= start.Length; offset += 4)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(start[offset..]) != BinaryInfoMarkerStart
                || BinaryPrimitives.ReadUInt32LittleEndian(start[(offset + 16)..]) != BinaryInfoMarkerEnd)
            {
                continue;
            }

            return ScanEntries(
                image,
                BinaryPrimitives.ReadUInt32LittleEndian(start[(offset + 4)..]),
                BinaryPrimitives.ReadUInt32LittleEndian(start[(offset + 8)..]));
        }

        return default;
    }

    private static BinaryInfoScan ScanEntries(PartialImage image, uint entriesStart, uint entriesEnd)
    {
        string? name = null;
        string? version = null;
        uint? usbId = null;
        uint? buildType = null;
        for (var entry = entriesStart; entry + 4 <= entriesEnd; entry += 4)
        {
            var read = image.TryReadAddress(entry, 4, out var pointer);
            if (read == PartialImage.Read.Missing)
            {
                return Missing(image, entry, 4);
            }

            if (read == PartialImage.Read.OutOfImage)
            {
                break;
            }

            var info = BinaryPrimitives.ReadUInt32LittleEndian(pointer);
            read = image.TryReadAddress(info, 12, out var fields);
            if (read == PartialImage.Read.Missing)
            {
                return Missing(image, info, 12);
            }

            if (read == PartialImage.Read.OutOfImage)
            {
                continue;
            }

            var type = BinaryPrimitives.ReadUInt16LittleEndian(fields);
            var tag = BinaryPrimitives.ReadUInt16LittleEndian(fields[2..]);
            var id = BinaryPrimitives.ReadUInt32LittleEndian(fields[4..]);
            var value = BinaryPrimitives.ReadUInt32LittleEndian(fields[8..]);

            if (type == BinaryInfoTypeIdAndInt && tag == BinaryInfoTagAuris && id == BinaryInfoIdAurisUsbId)
            {
                usbId = value;
                continue;
            }

            if (type == BinaryInfoTypeIdAndInt && tag == BinaryInfoTagAuris && id == BinaryInfoIdAurisBuildType)
            {
                buildType = value;
                continue;
            }

            if (type != BinaryInfoTypeIdAndString || tag != BinaryInfoTagRaspberryPi
                || id is not (BinaryInfoIdProgramName or BinaryInfoIdProgramVersion))
            {
                continue;
            }

            // A string may end anywhere; read what the image holds of it, up to MaxStringBytes.
            var length = (int)Math.Clamp((long)image.Length - ((long)value - PodFlashLayout.XipBase), 0, MaxStringBytes);
            if (length == 0)
            {
                continue;
            }

            read = image.TryReadAddress(value, length, out var text);
            if (read == PartialImage.Read.Missing)
            {
                return Missing(image, value, length);
            }

            if (read == PartialImage.Read.OutOfImage)
            {
                continue;
            }

            if (id == BinaryInfoIdProgramName)
            {
                name = ReadCString(text);
            }
            else
            {
                version = ReadCString(text);
            }
        }

        return new BinaryInfoScan(new BinaryInfo(name, version, usbId, buildType), null);
    }

    private static BinaryInfoScan Missing(PartialImage image, uint address, int length) =>
        new(null, image.FirstMissingPage(address - PodFlashLayout.XipBase, length));

    private static string ReadCString(ReadOnlySpan<byte> bytes)
    {
        var length = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(length < 0 ? bytes : bytes[..length]);
    }
}
