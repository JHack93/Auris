// ============================================================================
// HAND-WRITTEN stand-in for tools/protocol-gen output.
//
// Root CLAUDE.md §5.4: these types must eventually be GENERATED from the YAML
// schema under tools/protocol-gen/, never authored by hand. The generator does
// not exist yet; this file mirrors the decided v1 catalog in
// src/Auris.Service/CLAUDE.md §16.1 exactly (IDs, field order, field widths),
// so the generated file can replace it without any behavioral change.
// Shape the generator is expected to emit: blittable, Pack = 1, little-endian,
// one struct per message, static abstract Id.
// ============================================================================

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Auris.Contracts.Protocol;

public static class ProtocolInfo
{
    /// <summary>Control-channel protocol version carried by <see cref="Handshake"/> (root §5.6).</summary>
    public const ushort Version = 1;

    /// <summary>
    /// Declared maximum control-channel frame size (src/Auris.Service/CLAUDE.md §16.1). Frames are never padded to it:
    /// a transfer is always exactly <see cref="HeaderSize"/> + sizeof(payload) bytes.
    /// </summary>
    public const int MaxFrameSize = 64;

    /// <summary>Frame header: 1 byte message ID.</summary>
    public const int HeaderSize = 1;

    /// <summary>Volume on the wire is basis points of the Core Audio scalar (0..10000 ⇔ 0.0..1.0).</summary>
    public const ushort VolumeFullScale = 10000;

    /// <summary><see cref="AudioName.Alias"/> capacity in bytes (§16.4).</summary>
    public const int AudioAliasLength = 24;
}

/// <summary>Service→Pod IDs use 0x01–0x7F, Pod→Service IDs use 0x81–0xFF; allocation is append-only (§16.1).</summary>
public enum ControlMessageId : byte
{
    // Service -> Pod
    HandshakeRequest = 0x01, // pinned (§16.2)
    StateSync = 0x02,
    SetVolume = 0x03,
    SetMute = 0x04,
    HandshakeRejected = 0x05, // pinned (§16.2)
    AudioName = 0x06,
    ServiceStopping = 0x07,

    // Pod -> Service
    Handshake = 0x81, // pinned (§16.2)
    VolumeChanged = 0x82,
    MuteToggled = 0x83,
    ChangeStart = 0x84,
    ChangeEnd = 0x85,
}

/// <summary>Implemented by every control-channel message struct.</summary>
public interface IControlMessage
{
    static abstract ControlMessageId Id { get; }

    /// <summary>Payload bytes after the header — explicit, because an empty C# struct still has a size of 1.</summary>
    static abstract int PayloadSize { get; }
}

[Flags]
public enum StateSyncFlags : byte
{
    None = 0,
    Paired = 1 << 0,
    /// <summary>src/Auris.Service/CLAUDE.md §6.5 — paired but the audio endpoint is absent when clear.</summary>
    AudioAvailable = 1 << 1,
}

/// <summary>Audio endpoint direction carried by <see cref="AudioName"/>. Values mirror Core Audio's <c>EDataFlow</c>.</summary>
public enum AudioNameFlow : byte
{
    Render = 0,
    Capture = 1,
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct FirmwareVersion
{
    public byte Major;
    public byte Minor;
    public byte Patch;

    public FirmwareVersion(byte major, byte minor, byte patch)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
    }

    public override readonly string ToString() => $"{Major}.{Minor}.{Patch}";
}

[InlineArray(ProtocolInfo.AudioAliasLength)]
public struct AudioAlias
{
    private byte _element0;

    /// <summary>UTF-8, null-padded; truncated on a character boundary so no partial code point is ever sent.</summary>
    public static AudioAlias FromString(string alias)
    {
        var result = default(AudioAlias);
        Span<byte> span = result;
        var encoder = Encoding.UTF8.GetEncoder();
        encoder.Convert(alias, span, flush: true, out _, out _, out _);
        return result;
    }

    public static string ToString(in AudioAlias alias)
    {
        ReadOnlySpan<byte> span = alias;
        var length = span.IndexOf((byte)0);
        return Encoding.UTF8.GetString(length < 0 ? span : span[..length]);
    }
}

// ---------------------------------------------------------------- Service -> Pod

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct HandshakeRequest : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.HandshakeRequest;
    public static int PayloadSize => 0;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct StateSync : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.StateSync;
    public static int PayloadSize => 4;
    public ushort Volume;
    public byte Muted;
    public StateSyncFlags Flags;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct SetVolume : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.SetVolume;
    public static int PayloadSize => 2;
    public ushort Volume;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct SetMute : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.SetMute;
    public static int PayloadSize => 1;
    public byte Muted;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct HandshakeRejected : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.HandshakeRejected;
    public static int PayloadSize => 2;
    public ushort ExpectedProtocolVersion;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct AudioName : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.AudioName;
    public static int PayloadSize => 25;
    public AudioNameFlow Flow;
    public AudioAlias Alias;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ServiceStopping : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.ServiceStopping;
    public static int PayloadSize => 0;
}

// ---------------------------------------------------------------- Pod -> Service

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct Handshake : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.Handshake;
    public static int PayloadSize => 5;
    public ushort ProtocolVersion;
    public FirmwareVersion FirmwareVersion;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct VolumeChanged : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.VolumeChanged;
    public static int PayloadSize => 2;
    public ushort Volume;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct MuteToggled : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.MuteToggled;
    public static int PayloadSize => 1;
    public byte Muted;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ChangeStart : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.ChangeStart;
    public static int PayloadSize => 0;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ChangeEnd : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.ChangeEnd;
    public static int PayloadSize => 0;
}
