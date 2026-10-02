using System.Diagnostics;
using Auris.Spikes.Picoboot;

// PicobootClient list
// PicobootClient load <file.uf2> [--dry-run]
//
// Writes a Pod image into a Pod sitting in the boot ROM's loader, verifies it, and reboots it - what
// picotool load -v -x does, in the shape Service would need it.
const uint FlashBase = 0x10000000;
// The Pod's image budget (src/Auris.Pod/src/storage/flash_layout.h, POD_FLASH_IMAGE_LIMIT): nothing past it is
// ever written, so the blob and settings regions are out of reach whatever the UF2 contains.
const uint ImageLimit = FlashBase + 0x400000;

if (args.Length == 0) return Usage();

var devices = Picoboot.List();
if (args[0] == "list")
{
    Console.WriteLine(devices.Count == 0 ? "No RP2350 loader (PICOBOOT) present." : string.Join(Environment.NewLine, devices));
    return 0;
}
if (args[0] != "load" || args.Length < 2) return Usage();

var image = Uf2Image.Load(args[1], Uf2Image.FamilyRp2350ArmSecure);
foreach (var (family, address, size) in image.Skipped)
    Console.WriteLine($"skipped: family 0x{family:x8} block at 0x{address:x8} ({size} bytes)");
var first = image.Sectors.Keys.First();
var end = image.Sectors.Keys.Last() + 4096;
Console.WriteLine($"image: {image.Sectors.Count} sectors, 0x{first:x8}..0x{end:x8}");
if (first < FlashBase || end > ImageLimit)
{
    Console.Error.WriteLine($"refused: the image reaches outside the image budget 0x{FlashBase:x8}..0x{ImageLimit:x8}");
    return 2;
}
if (args.Contains("--dry-run")) return 0;

if (devices.Count != 1)
{
    Console.Error.WriteLine($"expected exactly one loader, found {devices.Count}");
    return 3;
}
Console.WriteLine($"device: {devices[0]}");

var clock = Stopwatch.StartNew();
using (var pico = Picoboot.Open(devices[0]))
{
    pico.ExclusiveAccess();
    pico.ExitXip();

    foreach (var (address, sector) in image.Sectors)
    {
        pico.Erase(address, (uint)sector.Length);
        pico.Write(address, sector);
    }
    Console.WriteLine($"written in {clock.Elapsed.TotalSeconds:N1} s");

    foreach (var (address, sector) in image.Sectors)
    {
        if (!pico.Read(address, (uint)sector.Length).AsSpan().SequenceEqual(sector))
        {
            Console.Error.WriteLine($"VERIFY FAILED at 0x{address:x8}; the Pod stays in the loader");
            return 4;
        }
    }
    Console.WriteLine($"verified in {clock.Elapsed.TotalSeconds:N1} s total");

    pico.Reboot(flags: 0, delayMs: 500);
}
Console.WriteLine("rebooting into the new image");
return 0;

static int Usage()
{
    Console.Error.WriteLine("usage: PicobootClient list | load <file.uf2> [--dry-run]");
    return 1;
}
