using System.Diagnostics;
using System.Globalization;
using Auris.Spikes.Picoboot;

// PicobootClient list
// PicobootClient load <file.uf2> [--slot <offset> <size>] [--update] [--dry-run]
// PicobootClient migrate <pt.uf2> <file.uf2> [--update] [--stop-after pt|half] [--dry-run]
// PicobootClient erase <offset> <size>
//
// Writes a Pod image into a Pod sitting in the boot ROM's loader, verifies it, and reboots it - what
// picotool load -v -x does, in the shape Service would need it.
//
// --slot (spike 2, tools/debug/fw-update-tbyb): write into an A/B slot at that flash offset instead of at 0. The image
// is linked at the start of flash either way; the boot ROM's address translation runs it from the slot, so only the
// write addresses move. Both numbers are hex flash offsets.
// --update: reboot with FLASH_UPDATE naming the slot, so the boot ROM tries it (and a TBYB image there gets one try).
//
// migrate (spike 3): move a Pod from today's flat layout to the A/B layout with nothing but the loader - write the
// partition table, then the image into slot A. --stop-after cuts it short on purpose (after the table, or half way
// through the image) and reboots, to see where an interrupted migration leaves the Pod.
const uint FlashBase = 0x10000000;
// The Pod's image budget (src/Auris.Pod/src/storage/flash_layout.h, POD_FLASH_IMAGE_LIMIT): nothing past it is
// ever written, so the blob and settings regions are out of reach whatever the UF2 contains.
const uint ImageLimit = FlashBase + 0x400000;
const uint RebootTypeFlashUpdate = 0x4;
// The A/B layout of tools/debug/fw-update-tbyb/pt.json: the table in the first 8 KB, slot A after it.
const uint TableEnd = FlashBase + 0x2000;
const uint SlotA = FlashBase + 0x2000, SlotSize = 0x1FE000;

if (args.Length == 0) return Usage();

var devices = Picoboot.List();
switch (args[0])
{
    case "list":
        Console.WriteLine(devices.Count == 0 ? "No RP2350 loader (PICOBOOT) present." : string.Join(Environment.NewLine, devices));
        return 0;
    case "load" when args.Length >= 2:
        return Load();
    case "migrate" when args.Length >= 3:
        return Migrate();
    case "erase" when args.Length >= 3:
        return Erase();
    default:
        return Usage();
}

int Load()
{
    uint slotBase = FlashBase, slotEnd = ImageLimit;
    var slotAt = Array.IndexOf(args, "--slot");
    if (slotAt >= 0)
    {
        if (slotAt + 2 >= args.Length) return Usage();
        slotBase = FlashBase + Hex(args[slotAt + 1]);
        slotEnd = slotBase + Hex(args[slotAt + 2]);
        if (slotEnd > ImageLimit)
        {
            Console.Error.WriteLine($"refused: the slot reaches past the image budget 0x{ImageLimit:x8}");
            return 2;
        }
    }

    var sectors = ImageSectors(args[1], slotBase, slotEnd);
    if (sectors is null) return 2;
    if (args.Contains("--dry-run")) return 0;

    using var pico = OpenOne();
    if (pico is null) return 3;
    var clock = Stopwatch.StartNew();
    if (!WriteAndVerify(pico, sectors, clock)) return 4;
    RebootInto(pico, slotBase, args.Contains("--update"));
    return 0;
}

int Migrate()
{
    var table = Uf2Image.Load(args[1], Uf2Image.FamilyAbsolute);
    Console.WriteLine($"table: {table.Sectors.Count} sectors at 0x{table.Sectors.Keys.First():x8}");
    if (table.Sectors.Count == 0 || table.Sectors.Keys.First() < FlashBase || table.Sectors.Keys.Last() + 4096 > TableEnd)
    {
        Console.Error.WriteLine($"refused: the partition table must lie inside 0x{FlashBase:x8}..0x{TableEnd:x8}");
        return 2;
    }
    var image = ImageSectors(args[2], SlotA, SlotA + SlotSize);
    if (image is null) return 2;

    var stopAt = Array.IndexOf(args, "--stop-after");
    var stop = stopAt >= 0 && stopAt + 1 < args.Length ? args[stopAt + 1] : null;
    if (stop is not (null or "pt" or "half")) return Usage();
    // --head-last: the slot's first sector holds the image's IMAGE_DEF, the block that makes the slot bootable at
    // all. Erasing it first and writing it last means an interruption anywhere leaves no image in the slot.
    var headLast = args.Contains("--head-last");
    if (headLast) image = image.Skip(1).Append(image.First()).ToDictionary();
    if (stop == "half") image = image.Take(image.Count / 2).ToDictionary();
    Console.WriteLine($"write order: 0x{image.Keys.First():x8} first, 0x{image.Keys.Last():x8} last ({image.Count} sectors)");
    if (args.Contains("--dry-run")) return 0;

    using var pico = OpenOne();
    if (pico is null) return 3;
    var clock = Stopwatch.StartNew();
    if (headLast) pico.Erase(SlotA, 4096);
    if (!WriteAndVerify(pico, table.Sectors, clock)) return 4;
    Console.WriteLine("partition table written");
    if (stop == "pt")
    {
        RebootInto(pico, FlashBase, update: false);
        Console.WriteLine("STOPPED after the partition table");
        return 0;
    }
    if (!WriteAndVerify(pico, image, clock)) return 4;
    if (stop == "half")
    {
        RebootInto(pico, FlashBase, update: false);
        Console.WriteLine($"STOPPED after {image.Count} sectors of the image");
        return 0;
    }
    RebootInto(pico, SlotA, args.Contains("--update"));
    return 0;
}

int Erase()
{
    var start = FlashBase + Hex(args[1]);
    var size = Hex(args[2]);
    if (start % 4096 != 0 || size % 4096 != 0 || start + size > ImageLimit)
    {
        Console.Error.WriteLine("refused: erase must be sector-aligned and inside the image budget");
        return 2;
    }
    using var pico = OpenOne();
    if (pico is null) return 3;
    pico.ExclusiveAccess();
    pico.ExitXip();
    pico.Erase(start, size);
    Console.WriteLine($"erased 0x{start:x8}..0x{start + size:x8}; the Pod stays in the loader");
    return 0;
}

Dictionary<uint, byte[]>? ImageSectors(string path, uint slotBase, uint slotEnd)
{
    var image = Uf2Image.Load(path, Uf2Image.FamilyRp2350ArmSecure);
    foreach (var (family, address, size) in image.Skipped)
        Console.WriteLine($"skipped: family 0x{family:x8} block at 0x{address:x8} ({size} bytes)");
    var sectors = image.Sectors.ToDictionary(s => s.Key - FlashBase + slotBase, s => s.Value);
    var first = sectors.Keys.Min();
    var end = sectors.Keys.Max() + 4096;
    Console.WriteLine($"image: {sectors.Count} sectors, written to 0x{first:x8}..0x{end:x8}");
    if (first >= slotBase && end <= slotEnd) return sectors;
    Console.Error.WriteLine($"refused: the image reaches outside 0x{slotBase:x8}..0x{slotEnd:x8}");
    return null;
}

Picoboot? OpenOne()
{
    if (devices.Count != 1)
    {
        Console.Error.WriteLine($"expected exactly one loader, found {devices.Count}");
        return null;
    }
    Console.WriteLine($"device: {devices[0]}");
    var pico = Picoboot.Open(devices[0]);
    pico.ExclusiveAccess();
    pico.ExitXip();
    return pico;
}

static bool WriteAndVerify(Picoboot pico, IReadOnlyDictionary<uint, byte[]> sectors, Stopwatch clock)
{
    foreach (var (address, sector) in sectors)
    {
        pico.Erase(address, (uint)sector.Length);
        pico.Write(address, sector);
    }
    Console.WriteLine($"written in {clock.Elapsed.TotalSeconds:N1} s");

    foreach (var (address, sector) in sectors)
    {
        if (!pico.Read(address, (uint)sector.Length).AsSpan().SequenceEqual(sector))
        {
            Console.Error.WriteLine($"VERIFY FAILED at 0x{address:x8}; the Pod stays in the loader");
            return false;
        }
    }
    Console.WriteLine($"verified in {clock.Elapsed.TotalSeconds:N1} s total");
    return true;
}

static void RebootInto(Picoboot pico, uint slotBase, bool update)
{
    if (update)
    {
        pico.Reboot(RebootTypeFlashUpdate, delayMs: 500, p0: slotBase);
        Console.WriteLine($"rebooting with FLASH_UPDATE at 0x{slotBase:x8}");
    }
    else
    {
        pico.Reboot(flags: 0, delayMs: 500);
        Console.WriteLine("rebooting");
    }
}

static uint Hex(string s) => uint.Parse(s.Replace("0x", ""), NumberStyles.HexNumber);

static int Usage()
{
    Console.Error.WriteLine("""
        usage: PicobootClient list
               PicobootClient load <file.uf2> [--slot <offset> <size>] [--update] [--dry-run]
               PicobootClient migrate <pt.uf2> <file.uf2> [--update] [--stop-after pt|half] [--dry-run]
               PicobootClient erase <offset> <size>
        """);
    return 1;
}
