// ============================================================================
// PLACEHOLDER — hand-written stand-in for tools/protocol-gen output.
//
// Root CLAUDE.md §5.4: these types must eventually be GENERATED from the YAML
// schema under tools/protocol-gen/, never authored by hand. This file exists
// only so Auris Service's architecture can compile and be tested before the
// generator exists. Its shape (blittable, Pack = 1, little-endian, one struct
// per message, static abstract Id) is what the generator is expected to emit;
// the message set, IDs and field encodings are provisional and will be
// replaced wholesale by the generated file.
// ============================================================================

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Auris.Contracts.Protocol;

public static class ProtocolInfo
{
    /// <summary>Control-channel protocol version carried by <see cref="Handshake"/> (root §5.6).</summary>
    public const ushort Version = 1;

    /// <summary>Fixed control-channel frame size (full-speed USB interrupt endpoint max packet size).</summary>
    public const int FrameSize = 64;

    /// <summary>Frame header: 1 byte message ID.</summary>
    public const int HeaderSize = 1;

    public const int SerialNumberLength = 16;

    /// <summary>Volume on the wire is basis points of the Core Audio scalar (0..10000 ⇔ 0.0..1.0).</summary>
    public const ushort VolumeFullScale = 10000;
}

public enum ControlMessageId : byte
{
    // Service -> Pod
    HandshakeRequest = 0x01, // provisional: lets Service (re)start a session with an already-connected Pod
    StateSync = 0x02,
    SetVolume = 0x03,
    SetMute = 0x04,

    // Pod -> Service
    Handshake = 0x81,
    VolumeChanged = 0x82,
    MuteToggled = 0x83,
    GestureStart = 0x84, // working name — src/Auris.Service/CLAUDE.md §3.6
    GestureEnd = 0x85,   // working name — src/Auris.Service/CLAUDE.md §3.6
}

/// <summary>Implemented by every control-channel message struct.</summary>
public interface IControlMessage
{
    static abstract ControlMessageId Id { get; }
}

[Flags]
public enum StateSyncFlags : byte
{
    None = 0,
    Paired = 1 << 0,
    /// <summary>src/Auris.Service/CLAUDE.md §6.5 — paired but the audio endpoint is absent when clear.</summary>
    AudioAvailable = 1 << 1,
}

[InlineArray(ProtocolInfo.SerialNumberLength)]
public struct SerialNumber
{
    private byte _element0;

    public static SerialNumber FromString(string serial)
    {
        var result = default(SerialNumber);
        Span<byte> span = result;
        var written = System.Text.Encoding.ASCII.GetBytes(serial.AsSpan(0, Math.Min(serial.Length, span.Length)), span);
        span[written..].Clear();
        return result;
    }

    public static string ToString(in SerialNumber serial)
    {
        ReadOnlySpan<byte> span = serial;
        var length = span.IndexOf((byte)0);
        return System.Text.Encoding.ASCII.GetString(length < 0 ? span : span[..length]);
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct HandshakeRequest : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.HandshakeRequest;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct StateSync : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.StateSync;
    public ushort VolumeBasisPoints;
    public byte Muted;
    public StateSyncFlags Flags;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct SetVolume : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.SetVolume;
    public ushort VolumeBasisPoints;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct SetMute : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.SetMute;
    public byte Muted;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct Handshake : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.Handshake;
    public ushort ProtocolVersion;
    public SerialNumber Serial;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct VolumeChanged : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.VolumeChanged;
    public ushort VolumeBasisPoints;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct MuteToggled : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.MuteToggled;
    public byte Muted;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct GestureStart : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.GestureStart;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct GestureEnd : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.GestureEnd;
}
