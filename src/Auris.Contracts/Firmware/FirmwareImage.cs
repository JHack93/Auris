using System.Buffers.Binary;

namespace Auris.Contracts.Firmware;

/// <summary>A staged firmware file that cannot be installed, and why — reported, with the Pod left alone (docs/service/23-pod-firmware-update.md §23.5).</summary>
public sealed class FirmwareImageException(string message) : Exception(message);

/// <summary>
/// An Auris Pod firmware image, read from a UF2 and checked before any Pod is touched (src/Auris.Service/CLAUDE.md
/// §23.5): only <c>rp2350-arm-s</c> blocks, contiguous from <see cref="PodFlashLayout.XipBase"/>, fitting one slot, a
/// try-before-you-buy image, carrying the version it was asked to be. The bytes are the image as linked at
/// <c>0x10000000</c>; which slot it goes into moves only the write addresses (docs/service/23-pod-firmware-update.md §23.3).
///
/// Shared rather than Service's own so Auris Nexus reads a local file's version with the same parser Service then
/// checks it against (docs/nexus/11-updates.md §11, "Install from file").
/// </summary>
public sealed class FirmwareImage
{
    private const uint Uf2Magic0 = 0x0A324655;
    private const uint Uf2Magic1 = 0x9E5D5157;
    private const uint Uf2MagicEnd = 0x0AB16F30;
    private const uint Uf2FlagNotMainFlash = 0x0000_0001;
    private const uint Uf2FlagFamilyIdPresent = 0x0000_2000;
    private const int Uf2BlockSize = 512;

    /// <summary>The UF2 family of an RP2350 Arm secure image (pico-sdk's <c>RP2350_ARM_S_FAMILY_ID</c>).</summary>
    public const uint FamilyRp2350ArmSecure = 0xe48bff59;

    private FirmwareImage(byte[] bytes, string version, int skippedBlocks)
    {
        Bytes = bytes;
        Version = version;
        SkippedBlocks = skippedBlocks;
    }

    /// <summary>The image from its first byte, padded with 0xFF to a whole number of sectors.</summary>
    public byte[] Bytes { get; }

    public int SectorCount => Bytes.Length / (int)PodFlashLayout.SectorSize;

    /// <summary>The program version the image declares (binary info), e.g. "0.6.0".</summary>
    public string Version { get; }

    /// <summary>
    /// Blocks of other families, never written. pico-sdk 2.x adds an <c>absolute</c>-family block at
    /// <c>0x10FFFF00</c>, inside the Pod's settings region: writing it would erase the journal's last sector.
    /// </summary>
    public int SkippedBlocks { get; }

    public static FirmwareImage Load(string path, string expectedVersion)
    {
        byte[] file;
        try
        {
            file = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FirmwareImageException($"The firmware file could not be read: {ex.Message}");
        }

        return Parse(file, expectedVersion);
    }

    /// <summary>
    /// The version a UF2 declares, after the same checks <see cref="Load"/> makes — for a caller that does not know it
    /// yet and must name it to Service (<c>update-firmware --version</c>).
    /// </summary>
    public static string ReadVersion(string path)
    {
        byte[] file;
        try
        {
            file = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FirmwareImageException($"The firmware file could not be read: {ex.Message}");
        }

        return Parse(file, expectedVersion: null).Version;
    }

    /// <summary>Checks a UF2 and lays out its image; a null <paramref name="expectedVersion"/> accepts whatever it declares.</summary>
    public static FirmwareImage Parse(ReadOnlySpan<byte> uf2, string? expectedVersion)
    {
        if (uf2.Length == 0 || uf2.Length % Uf2BlockSize != 0)
        {
            throw new FirmwareImageException("Not a UF2 file: its size is not a whole number of 512-byte blocks.");
        }

        var data = new SortedDictionary<uint, byte[]>();
        var skipped = 0;
        for (var offset = 0; offset < uf2.Length; offset += Uf2BlockSize)
        {
            var block = uf2.Slice(offset, Uf2BlockSize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(block) != Uf2Magic0
                || BinaryPrimitives.ReadUInt32LittleEndian(block[4..]) != Uf2Magic1
                || BinaryPrimitives.ReadUInt32LittleEndian(block[508..]) != Uf2MagicEnd)
            {
                throw new FirmwareImageException($"Not a UF2 file: bad block marker at byte {offset}.");
            }

            var flags = BinaryPrimitives.ReadUInt32LittleEndian(block[8..]);
            var address = BinaryPrimitives.ReadUInt32LittleEndian(block[12..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(block[16..]);
            var family = (flags & Uf2FlagFamilyIdPresent) != 0 ? BinaryPrimitives.ReadUInt32LittleEndian(block[28..]) : 0;
            if ((flags & Uf2FlagNotMainFlash) != 0 || family != FamilyRp2350ArmSecure)
            {
                skipped++;
                continue;
            }

            if (size == 0 || size > 476)
            {
                throw new FirmwareImageException($"Malformed UF2 block at byte {offset}: payload of {size} bytes.");
            }

            if (address < PodFlashLayout.XipBase || address + size > PodFlashLayout.XipBase + PodFlashLayout.SlotBytes)
            {
                throw new FirmwareImageException(
                    $"The image reaches 0x{address:X8}, outside the {PodFlashLayout.SlotBytes / 1024} KB a Pod's slot holds.");
            }

            if (!data.TryAdd(address, block.Slice(32, (int)size).ToArray()))
            {
                throw new FirmwareImageException($"The UF2 writes address 0x{address:X8} twice.");
            }
        }

        if (data.Count == 0)
        {
            throw new FirmwareImageException("The UF2 holds no RP2350 Arm image.");
        }

        var image = Assemble(data);
        var imageDef = PicobinImage.ReadImageDef(image);
        if (!imageDef.Present || !imageDef.IsExecutable)
        {
            throw new FirmwareImageException("The image has no executable IMAGE_DEF: it is not RP2350 firmware the boot ROM would start.");
        }

        if (!imageDef.IsTbyb)
        {
            throw new FirmwareImageException(
                "The image is not try-before-you-buy, so a broken one could not fall back to the previous firmware.");
        }

        var version = PicobinImage.ReadProgramVersion(image)
            ?? throw new FirmwareImageException("The image does not declare its firmware version.");
        if (expectedVersion is not null && !string.Equals(version, expectedVersion, StringComparison.Ordinal))
        {
            throw new FirmwareImageException($"The image is firmware {version}, not the {expectedVersion} that was asked for.");
        }

        return new FirmwareImage(image, version, skipped);
    }

    /// <summary>Lays the blocks out from <see cref="PodFlashLayout.XipBase"/>; a gap would be an image the boot ROM half-reads.</summary>
    private static byte[] Assemble(SortedDictionary<uint, byte[]> data)
    {
        var first = data.Keys.First();
        if (first != PodFlashLayout.XipBase)
        {
            throw new FirmwareImageException($"The image starts at 0x{first:X8}, not at 0x{PodFlashLayout.XipBase:X8}.");
        }

        var last = data.Last();
        var length = (int)(last.Key + (uint)last.Value.Length - PodFlashLayout.XipBase);
        var sectors = (length + (int)PodFlashLayout.SectorSize - 1) / (int)PodFlashLayout.SectorSize;
        var image = new byte[sectors * (int)PodFlashLayout.SectorSize];
        Array.Fill(image, (byte)0xFF);

        var expected = PodFlashLayout.XipBase;
        foreach (var (address, payload) in data)
        {
            if (address != expected)
            {
                throw new FirmwareImageException($"The image has a gap or an overlap at 0x{expected:X8}.");
            }

            payload.CopyTo(image, (int)(address - PodFlashLayout.XipBase));
            expected = address + (uint)payload.Length;
        }

        return image;
    }
}
