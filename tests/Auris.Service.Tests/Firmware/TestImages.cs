using System.Buffers.Binary;
using System.Text;
using Auris.Contracts.Firmware;

namespace Auris.Service.Tests.Firmware;

/// <summary>
/// Small synthetic RP2350 images and UF2 files, laid out the way pico-sdk lays out the real ones
/// (docs/service/23-pod-firmware-update.md §23.5): an IMAGE_DEF block, binary info with a program version, name and
/// Auris USB ID (docs/pod/10-firmware-update.md §10.8), 256-byte UF2 blocks.
/// </summary>
internal static class TestImages
{
    public const uint FamilyAbsolute = 0xe48bff57;

    // Where Auris's own build puts them (2026-10-03): the binary info header is past the first 256 bytes, which is not
    // where pico-sdk's own comment says to look — the parser once missed it for exactly that reason.
    private const int BinaryInfoHeaderAt = 0x124;
    private const int ImageDefAt = 0x100;
    private const int BinaryInfoEntriesAt = 0x200;
    private const int VersionEntryAt = 0x210;
    private const int VersionTextAt = 0x230;

    // Past the first 4 KB a loader read covers, as in a real image (the name sat ~190 KB in on 2026-10-08), and the name
    // straddling a page boundary, so a partial read has to fetch pages and join them.
    private const int NameEntryAt = 0x1F00;
    private const int NameTextAt = 0x20FC;
    private const int UsbIdEntryAt = 0x2210;
    private const int BuildTypeEntryAt = 0x2230;

    /// <summary>
    /// An image of <paramref name="sectors"/> sectors (the name and USB ID need 3; a smaller image leaves them out); every byte after the metadata says which sector it is in.
    /// <paramref name="programName"/> and <paramref name="usbId"/> are left out when null: an image before the USB ID entry
    /// carries the name only, another program's image neither of Auris's. <paramref name="buildType"/> is left out when null, as in
    /// every image up to 0.7.0.
    /// </summary>
    public static byte[] Image(
        string version = "0.6.0", bool tbyb = true, int sectors = 3, bool withVersion = true,
        string? programName = PicobinImage.AurisProgramName, uint? usbId = PicobinImage.AurisUsbId, uint? buildType = null)
    {
        var image = new byte[sectors * (int)PodFlashLayout.SectorSize];
        for (var i = 0; i < image.Length; i++)
        {
            image[i] = (byte)(0x40 + i / (int)PodFlashLayout.SectorSize);
        }

        WriteImageDef(image, ImageDefAt, tbyb);

        if (withVersion)
        {
            Word(image, BinaryInfoHeaderAt, 0x7188ebf2);
            Word(image, BinaryInfoHeaderAt + 4, Xip(BinaryInfoEntriesAt));
            Word(image, BinaryInfoHeaderAt + 8, Xip(BinaryInfoEntriesAt + 16));
            Word(image, BinaryInfoHeaderAt + 12, 0);
            Word(image, BinaryInfoHeaderAt + 16, 0xe71aa390);

            Word(image, BinaryInfoEntriesAt, Xip(VersionEntryAt));
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(VersionEntryAt), 6); // ID_AND_STRING
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(VersionEntryAt + 2), 'R' | ('P' << 8));
            Word(image, VersionEntryAt + 4, 0x11a9bc3a); // PROGRAM_VERSION_STRING
            Word(image, VersionEntryAt + 8, Xip(VersionTextAt));
            var text = Encoding.ASCII.GetBytes(version + "\0");
            text.CopyTo(image, VersionTextAt);

            // Unused entry slots point at RAM, which a reader must skip rather than follow.
            Word(image, BinaryInfoEntriesAt + 4, 0x2000_0000);
            Word(image, BinaryInfoEntriesAt + 8, 0x2000_0000);
            Word(image, BinaryInfoEntriesAt + 12, 0x2000_0000);
            var roomForAuris = image.Length >= 3 * (int)PodFlashLayout.SectorSize;
            if (programName is not null && roomForAuris)
            {
                Word(image, BinaryInfoEntriesAt + 4, Xip(NameEntryAt));
                BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(NameEntryAt), 6); // ID_AND_STRING
                BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(NameEntryAt + 2), 'R' | ('P' << 8));
                Word(image, NameEntryAt + 4, 0x02031c86); // PROGRAM_NAME
                Word(image, NameEntryAt + 8, Xip(NameTextAt));
                Encoding.ASCII.GetBytes(programName + "\0").CopyTo(image, NameTextAt);
            }

            if (usbId is { } id && roomForAuris)
            {
                Word(image, BinaryInfoEntriesAt + 8, Xip(UsbIdEntryAt));
                BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(UsbIdEntryAt), 5); // ID_AND_INT
                BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(UsbIdEntryAt + 2), 'A' | ('U' << 8));
                Word(image, UsbIdEntryAt + 4, 0x5f0b2c71);
                Word(image, UsbIdEntryAt + 8, id);
            }

            if (buildType is { } build && roomForAuris)
            {
                Word(image, BinaryInfoEntriesAt + 12, Xip(BuildTypeEntryAt));
                BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(BuildTypeEntryAt), 5); // ID_AND_INT
                BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(BuildTypeEntryAt + 2), 'A' | ('U' << 8));
                Word(image, BuildTypeEntryAt + 4, 0x3c7e91a4);
                Word(image, BuildTypeEntryAt + 8, build);
            }
        }

        return image;
    }

    /// <summary>A block with one IMAGE_TYPE item, as the boot ROM finds it in a slot's first sector.</summary>
    public static void WriteImageDef(byte[] buffer, int at, bool tbyb)
    {
        Word(buffer, at, 0xffffded3);
        buffer[at + 4] = 0x42; // IMAGE_TYPE, 1 word
        buffer[at + 5] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(at + 6), (ushort)(0x1 | (tbyb ? 0x8000 : 0)));
        buffer[at + 8] = 0xff; // LAST, covering the 1 word before it
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(at + 9), 1);
        buffer[at + 11] = 0;
        Word(buffer, at + 12, 0); // next block: itself
        Word(buffer, at + 16, 0xab123579);
    }

    /// <summary>A slot's first sector: erased, or holding a confirmed or unconfirmed image.</summary>
    public static byte[] SlotStart(bool present, bool tbyb = false)
    {
        var sector = Erased((int)PodFlashLayout.SectorSize);
        if (present)
        {
            WriteImageDef(sector, ImageDefAt, tbyb);
        }

        return sector;
    }

    public static byte[] Erased(int length)
    {
        var bytes = new byte[length];
        Array.Fill(bytes, (byte)0xFF);
        return bytes;
    }

    /// <summary>
    /// The image as a UF2, plus — as pico-sdk 2.x always adds — one absolute-family block at 0x10FFFF00, inside the
    /// Pod's settings region.
    /// </summary>
    public static byte[] Uf2(byte[] image, uint baseAddress = PodFlashLayout.XipBase, bool withAbsoluteBlock = true, uint family = FirmwareImage.FamilyRp2350ArmSecure)
    {
        var blocks = new List<(uint Address, byte[] Payload, uint Family)>();
        for (var offset = 0; offset < image.Length; offset += 256)
        {
            blocks.Add((baseAddress + (uint)offset, image.AsSpan(offset, Math.Min(256, image.Length - offset)).ToArray(), family));
        }

        if (withAbsoluteBlock)
        {
            blocks.Add((0x10FFFF00, new byte[256], FamilyAbsolute));
        }

        return Uf2Blocks(blocks);
    }

    public static byte[] Uf2Blocks(IReadOnlyList<(uint Address, byte[] Payload, uint Family)> blocks)
    {
        var uf2 = new byte[blocks.Count * 512];
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = uf2.AsSpan(i * 512, 512);
            BinaryPrimitives.WriteUInt32LittleEndian(block, 0x0A324655);
            BinaryPrimitives.WriteUInt32LittleEndian(block[4..], 0x9E5D5157);
            BinaryPrimitives.WriteUInt32LittleEndian(block[8..], 0x2000); // family ID present
            BinaryPrimitives.WriteUInt32LittleEndian(block[12..], blocks[i].Address);
            BinaryPrimitives.WriteUInt32LittleEndian(block[16..], (uint)blocks[i].Payload.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(block[20..], (uint)i);
            BinaryPrimitives.WriteUInt32LittleEndian(block[24..], (uint)blocks.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(block[28..], blocks[i].Family);
            blocks[i].Payload.CopyTo(block[32..]);
            BinaryPrimitives.WriteUInt32LittleEndian(block[508..], 0x0AB16F30);
        }

        return uf2;
    }

    private static uint Xip(int offset) => PodFlashLayout.XipBase + (uint)offset;

    private static void Word(byte[] buffer, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(at), value);
}
