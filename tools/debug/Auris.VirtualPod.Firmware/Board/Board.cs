using System.Diagnostics;
using Auris.Contracts.Protocol;

namespace Auris.VirtualPod.Firmware.Board;

// The seams where the real board's hardware is replaced (docs/service/09-debug-bridge.md §9.2). Everything above them is
// the firmware's logic; everything below them is the emulator's.

/// <summary>The firmware's time base (<c>get_absolute_time</c>): monotonic milliseconds since boot.</summary>
public interface IPodClock
{
    long NowMs { get; }
}

public sealed class SystemPodClock : IPodClock
{
    private readonly Stopwatch _sinceBoot = Stopwatch.StartNew();

    public long NowMs => _sinceBoot.ElapsedMilliseconds;
}

/// <summary>
/// What TinyUSB's device stack gives <c>auris_link.c</c>: whether the device is mounted and awake (<c>tud_ready</c>), and
/// one transfer at a time on each IN endpoint. A started transfer completes only when the host reads it; the completion
/// comes back to Core 0 as <see cref="PodFirmware.OnInTransferComplete"/> or <see cref="PodFirmware.OnDataInTransferComplete"/>,
/// in Core 0's context, like <c>auris_xfer_cb</c>.
/// </summary>
public interface IUsbPort
{
    bool Ready { get; }

    /// <summary>The Control channel's Interrupt IN.</summary>
    void StartInTransfer(byte[] frame);

    /// <summary>The Data channel's Bulk IN: one packet of at most 64 bytes.</summary>
    void StartDataInTransfer(byte[] packet);
}

/// <summary>The settings sector at <c>0xFF0000</c> (docs/pod/09-runtime-tunables.md §9.3): one record, read at boot, written on commit.</summary>
public interface IPodFlash
{
    PodSettingsValues? Load();

    void Save(PodSettingsValues values);
}

public sealed class RamPodFlash : IPodFlash
{
    public PodSettingsValues? Stored { get; private set; }

    public int Writes { get; private set; }

    public PodSettingsValues? Load() => Stored;

    public void Save(PodSettingsValues values)
    {
        Stored = values;
        Writes++;
    }
}

/// <summary>
/// Facts the real firmware has compiled in (<c>pod_version.h</c>, <c>POD_BUILD_TYPE_ID</c>, <c>AURIS_PROTOCOL_VERSION</c>)
/// or reads from the chip (the USB serial). Variable here so a mismatch or a Release build can be emulated.
/// </summary>
public sealed record PodIdentityInfo(string Serial, ushort ProtocolVersion, FirmwareVersion FirmwareVersion, PodBuildType BuildType)
{
    /// <summary><c>POD_DEV_TOOLS</c>: compiled into Debug and Dev-Release firmware only (docs/pod/07-toolchain-build.md §7.2).</summary>
    public bool DevTools => BuildType != PodBuildType.Release;

    public static PodIdentityInfo Default(string serial) =>
        new(serial, ProtocolInfo.Version, new FirmwareVersion(0, 9, 0), PodBuildType.DevRelease);
}

/// <summary>The one thing the firmware asks of the chip besides its peripherals: <c>rom_reset_usb_boot</c>.</summary>
public interface IPodChip
{
    void RebootToLoader();
}
