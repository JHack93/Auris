namespace Auris.Service.Firmware;

/// <summary>
/// What the boot ROM reports about the boot before this one (<c>get_sys_info</c> BOOT_INFO): the partition it started
/// last, -1 when none (or not known).
/// </summary>
public readonly record struct LoaderBootInfo(int LastBootedPartition);

/// <summary>
/// What the boot ROM reports about the chip and its flash (<c>get_sys_info</c> CHIP_INFO and FLASH_DEV_INFO), read during
/// Pod-setup detection (docs/root/05-interoperability.md §5.8). <c>ChipId</c> is the 64-bit unique ID as picotool prints
/// it; <c>FlashSizeBytes</c> is the CS0 size the ROM detected, null when it reports none.
/// </summary>
public readonly record struct LoaderChipInfo(ulong ChipId, long? FlashSizeBytes);

/// <summary>
/// The RP2350 boot ROM's USB loader (PICOBOOT), the commands the firmware update uses (src/Auris.Service/CLAUDE.md
/// §23.2) — the seam the slot rules are tested through. The loader enforces nothing about where it writes: every rule is
/// the caller's (docs/service/23-pod-firmware-update.md §23.3). Addresses are XIP addresses. A failed command throws <see cref="IOException"/>.
/// </summary>
public interface IPicoboot : IAsyncDisposable
{
    Task ExclusiveAccessAsync(CancellationToken cancellationToken);

    Task ExitXipAsync(CancellationToken cancellationToken);

    /// <summary>Erases whole sectors: <paramref name="address"/> and <paramref name="size"/> are sector-aligned.</summary>
    Task EraseAsync(uint address, uint size, CancellationToken cancellationToken);

    /// <summary>Programs already-erased flash; <paramref name="data"/> is a whole number of 256-byte pages.</summary>
    Task WriteAsync(uint address, ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    Task<byte[]> ReadAsync(uint address, uint size, CancellationToken cancellationToken);

    Task<LoaderBootInfo> GetBootInfoAsync(CancellationToken cancellationToken);

    Task<LoaderChipInfo> GetChipInfoAsync(CancellationToken cancellationToken);

    /// <summary>REBOOT2. The loader answers, then reboots after <paramref name="delayMs"/>.</summary>
    Task RebootAsync(uint flags, uint delayMs, uint param0, uint param1, CancellationToken cancellationToken);
}

/// <summary>REBOOT2 values used here (pico-sdk <c>boot/picoboot_constants.h</c>).</summary>
public static class PicobootReboot
{
    public const uint TypeNormal = 0x0;

    /// <summary>Back into the loader; param0 bit 0 disables its mass-storage drive (docs/service/23-pod-firmware-update.md §23.2).</summary>
    public const uint TypeBootsel = 0x2;

    /// <summary>Boot the image at param0 (a slot's XIP address) once, as a trial (docs/pod/10-firmware-update.md §10.5).</summary>
    public const uint TypeFlashUpdate = 0x4;

    public const uint BootselDisableMassStorage = 0x01;
}
