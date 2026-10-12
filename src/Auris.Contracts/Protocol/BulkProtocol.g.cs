// ================================================================================================
// GENERATED — DO NOT EDIT. Source: tools/protocol-gen/schema/control_protocol.yaml
// Regenerate with: python tools/protocol-gen/generate.py
//
// The Bulk (Data) channel's transfer header and kinds, and the Pod tunables catalog
// (docs/root/05-interoperability.md §5.3, docs/pod/09-runtime-tunables.md §9).
// ================================================================================================

using System.Runtime.InteropServices;

namespace Auris.Contracts.Protocol;

public static class BulkProtocolInfo
{
    /// <summary>The Bulk endpoints' packet size; a transfer's header shares the first packet with the payload.</summary>
    public const int PacketSize = 64;

    /// <summary>Size of <see cref="BulkHeader"/> on the wire.</summary>
    public const int HeaderSize = 12;

    /// <summary>The longest valid <see cref="BulkKind.TunablesSet"/> payload: every tunable overridden once.</summary>
    public const int TunablesSetMaxLength = 80;

    /// <summary>The longest <see cref="BulkKind.TunablesEcho"/> payload.</summary>
    public const int TunablesEchoMaxLength = 164;
}

/// <summary>What a Bulk transfer carries. Service→Pod 0x01–0x7F, Pod→Service 0x81–0xFF; a reply is its request | 0x80.</summary>
public enum BulkKind : byte
{
    TunablesSet = 0x01,
    TunablesEcho = 0x81,
}

/// <summary>A reply's verdict on the request it answers. Anything but Ok leaves the Pod's values as they were, and the reply still carries them.</summary>
public enum BulkStatus : byte
{
    Ok = 0x00,
    Unsupported = 0x01,
    BadLength = 0x02,
    BadCrc = 0x03,
    DuplicateKey = 0x04,
    Malformed = 0x05,
}

/// <summary>A tunable's wire type. Integers only; f32 is not defined until a tunable needs it.</summary>
public enum TunableType : byte
{
    U8 = 0x01,
    I8 = 0x02,
    U16 = 0x03,
    I16 = 0x04,
    U32 = 0x05,
    I32 = 0x06,
}

/// <summary>Why the Pod skipped one TunablesSet entry. The rest of the set is still adopted.</summary>
public enum TunableRejectReason : byte
{
    UnknownKey = 0x01,
    WrongType = 0x02,
}

/// <summary>The header that opens every Bulk transfer, in either direction. Little-endian, no padding.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct BulkHeader
{
    public BulkKind Kind;
    public BulkStatus Status;
    public ushort Seq;
    public uint Length;
    public uint Crc32;
}

/// <summary>Every Pod tunable's wire key: stable, append-only, never reused.</summary>
public enum TunableKey : ushort
{
    ResyncTimeoutMs = 0x0001,
    ServiceStallTimeoutMs = 0x0002,
    ResyncGraceMs = 0x0003,
    BulkReceiveTimeoutMs = 0x0004,
    BulkSendTimeoutMs = 0x0005,
    TickMs = 0x0101,
    ReadPeriodMs = 0x0102,
    MoveCancelPx = 0x0103,
    ArcGapToleranceDeg = 0x0104,
    ArcChangeRate = 0x0105,
    ContactConfirmMs = 0x0106,
    SlideCommitPct = 0x0107,
    SlideFlingPxS = 0x0108,
    SlideSettlePxS = 0x0109,
    ScrollFlingMinPxS = 0x010A,
    ScrollDecelPxS2 = 0x010B,
}

/// <summary>Which firmware file owns a tunable: protocol timing paired with the PC, or input calibration.</summary>
public enum TunableGroup
{
    Link,
    Input,
}

/// <summary>
/// One Pod tunable as the contract declares it. <c>Name</c> is the kebab-case key used on the pipe; the firmware
/// clamps to <c>Min</c>..<c>Max</c> and starts on <c>Default</c>.
/// </summary>
public sealed record TunableDefinition(
    TunableKey Key, string Name, TunableGroup Group, TunableType Type, long Default, long Min, long Max, string Description);

public static class TunableCatalog
{
    public static IReadOnlyList<TunableDefinition> All { get; } =
    [
        new(TunableKey.ResyncTimeoutMs, "resync-timeout-ms", TunableGroup.Link, TunableType.U16, 2000, 200, 10000,
            "How long the Pod waits for Service's resync when its own ChangeEnd never reached the host."),
        new(TunableKey.ServiceStallTimeoutMs, "service-stall-timeout-ms", TunableGroup.Link, TunableType.U16, 1000, 200, 10000,
            "How long a frame may sit in flight before the Pod concludes nobody is reading it."),
        new(TunableKey.ResyncGraceMs, "resync-grace-ms", TunableGroup.Link, TunableType.U16, 400, 200, 10000,
            "How long the Pod waits for something it has reason to expect immediately, after the prompting frame was delivered."),
        new(TunableKey.BulkReceiveTimeoutMs, "bulk-receive-timeout-ms", TunableGroup.Link, TunableType.U16, 500, 100, 10000,
            "How long the Pod waits for the next packet of a transfer before dropping it."),
        new(TunableKey.BulkSendTimeoutMs, "bulk-send-timeout-ms", TunableGroup.Link, TunableType.U16, 500, 100, 10000,
            "How long a reply packet may wait for the host to read it before the Pod drops the reply."),
        new(TunableKey.TickMs, "tick-ms", TunableGroup.Input, TunableType.U16, 2, 1, 20,
            "Core 1's loop period; keep it well under read_period_ms."),
        new(TunableKey.ReadPeriodMs, "read-period-ms", TunableGroup.Input, TunableType.U16, 5, 1, 50,
            "How often LVGL takes what the touch driver has queued."),
        new(TunableKey.MoveCancelPx, "move-cancel-px", TunableGroup.Input, TunableType.U16, 40, 8, 200,
            "How far a finger may travel before a press on the mute area stops being a tap."),
        new(TunableKey.ArcGapToleranceDeg, "arc-gap-tolerance-deg", TunableGroup.Input, TunableType.U16, 12, 0, 44,
            "How far past either end of the arc's sweep a press still counts as aiming at that end."),
        new(TunableKey.ArcChangeRate, "arc-change-rate", TunableGroup.Input, TunableType.U16, 3600, 90, 20000,
            "The arc's slew rate, in degrees per second."),
        new(TunableKey.ContactConfirmMs, "contact-confirm-ms", TunableGroup.Input, TunableType.U16, 100, 20, 2000,
            "How long a contact may go without a fresh interrupt before the controller is asked directly."),
        new(TunableKey.SlideCommitPct, "slide-commit-pct", TunableGroup.Input, TunableType.U16, 25, 5, 95,
            "How far along its travel a panel must be dragged, in percent, for a release to finish the movement."),
        new(TunableKey.SlideFlingPxS, "slide-fling-px-s", TunableGroup.Input, TunableType.U16, 300, 100, 5000,
            "A release faster than this, in px/s, finishes or undoes the movement however far it was dragged."),
        new(TunableKey.SlideSettlePxS, "slide-settle-px-s", TunableGroup.Input, TunableType.U16, 2000, 300, 10000,
            "How fast a released panel travels the rest of the way, in px/s."),
        new(TunableKey.ScrollFlingMinPxS, "scroll-fling-min-px-s", TunableGroup.Input, TunableType.U16, 300, 50, 5000,
            "A list released faster than this, in px/s, carries on scrolling."),
        new(TunableKey.ScrollDecelPxS2, "scroll-decel-px-s2", TunableGroup.Input, TunableType.U16, 1500, 500, 20000,
            "How fast a scrolling list slows down, in px/s²."),
    ];

    /// <summary>The value's size on the wire, or 0 for a type this contract does not define.</summary>
    public static int SizeOf(TunableType type) => type switch
    {
        TunableType.U8 or TunableType.I8 => 1,
        TunableType.U16 or TunableType.I16 => 2,
        TunableType.U32 or TunableType.I32 => 4,
        _ => 0,
    };
}
