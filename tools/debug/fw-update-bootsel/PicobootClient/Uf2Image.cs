using System.Buffers.Binary;

namespace Auris.Spikes.Picoboot;

// A flash UF2 reduced to what gets written: the blocks for one family, as 4 KB sectors keyed by address.
// Blocks of any other family are skipped and reported. pico-sdk 2.x puts an "absolute"-family block at
// 0x10FFFF00 (the RP2350-E10 workaround), which on the Pod is inside the settings region - writing it would
// erase the journal's last sector.
internal sealed class Uf2Image
{
    public const uint FamilyRp2350ArmSecure = 0xe48bff59;
    public const uint FamilyAbsolute = 0xe48bff57;
    private const uint SectorSize = 4096;

    public SortedDictionary<uint, byte[]> Sectors { get; } = new();
    public List<(uint Family, uint Address, uint Size)> Skipped { get; } = [];

    public static Uf2Image Load(string path, uint family)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length % 512 != 0) throw new InvalidDataException("not a UF2: size is not a multiple of 512");
        var image = new Uf2Image();
        for (var offset = 0; offset < data.Length; offset += 512)
        {
            var block = data.AsSpan(offset, 512);
            if (BinaryPrimitives.ReadUInt32LittleEndian(block) != 0x0A324655 ||
                BinaryPrimitives.ReadUInt32LittleEndian(block[4..]) != 0x9E5D5157 ||
                BinaryPrimitives.ReadUInt32LittleEndian(block[508..]) != 0x0AB16F30)
                throw new InvalidDataException($"bad UF2 magic in block at {offset}");

            var flags = BinaryPrimitives.ReadUInt32LittleEndian(block[8..]);
            var address = BinaryPrimitives.ReadUInt32LittleEndian(block[12..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(block[16..]);
            var blockFamily = (flags & 0x2000) != 0 ? BinaryPrimitives.ReadUInt32LittleEndian(block[28..]) : 0;
            if ((flags & 0x1) != 0 || blockFamily != family)
            {
                image.Skipped.Add((blockFamily, address, size));
                continue;
            }

            var sectorBase = address & ~(SectorSize - 1);
            if (address + size > sectorBase + SectorSize) throw new InvalidDataException($"block at 0x{address:x8} crosses a sector");
            if (!image.Sectors.TryGetValue(sectorBase, out var sector))
            {
                sector = new byte[SectorSize];
                Array.Fill(sector, (byte)0xFF);
                image.Sectors[sectorBase] = sector;
            }
            block.Slice(32, (int)size).CopyTo(sector.AsSpan((int)(address - sectorBase)));
        }
        return image;
    }
}
