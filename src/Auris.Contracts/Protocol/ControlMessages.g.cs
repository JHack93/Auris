// ================================================================================================
// GENERATED — DO NOT EDIT. Source: tools/protocol-gen/schema/control_protocol.yaml
// Regenerate with: python tools/protocol-gen/generate.py
//
// Shape: blittable, Pack = 1, little-endian, one struct per message, static abstract Id.
// ================================================================================================

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Auris.Contracts.Protocol;

public static class ProtocolInfo
{
    /// <summary>Control-channel protocol version carried by <see cref="Handshake"/> (docs/root/05-interoperability.md §5.6).</summary>
    public const ushort Version = 7;

    /// <summary>
    /// Declared maximum control-channel frame size (docs/service/16-pod-protocol.md §16.1). Frames are never padded to it:
    /// a transfer is always exactly <see cref="HeaderSize"/> + sizeof(payload) bytes.
    /// </summary>
    public const int MaxFrameSize = 64;

    /// <summary>Frame header: 1 byte message ID.</summary>
    public const int HeaderSize = 1;

    /// <summary>Volume on the wire is basis points of the Core Audio scalar (0..10000 ⇔ 0.0..1.0).</summary>
    public const ushort VolumeFullScale = 10000;

    /// <summary><see cref="AudioName.Alias"/> capacity in bytes (docs/service/16-pod-protocol.md §16.4).</summary>
    public const int AudioAliasLength = 24;
}

/// <summary>Service→Pod IDs use 0x01–0x7F, Pod→Service IDs use 0x81–0xFF; allocation is append-only (docs/service/16-pod-protocol.md §16.1).</summary>
public enum ControlMessageId : byte
{
    // Service -> Pod
    HandshakeRequest = 0x01, // pinned (docs/service/16-pod-protocol.md §16.2)
    StateSync = 0x02,
    SetVolume = 0x03,
    SetMute = 0x04,
    HandshakeRejected = 0x05, // pinned (docs/service/16-pod-protocol.md §16.2)
    AudioName = 0x06,
    ServiceStopping = 0x07,
    PodName = 0x08,
    EnterLoader = 0x09, // pinned (docs/service/16-pod-protocol.md §16.2)

    // Pod -> Service
    Handshake = 0x81, // pinned (docs/service/16-pod-protocol.md §16.2)
    VolumeChanged = 0x82,
    MuteToggled = 0x83,
    ChangeStart = 0x84,
    ChangeEnd = 0x85,
    ResyncRequest = 0x86,
    EnterLoaderAck = 0x87, // pinned (docs/service/16-pod-protocol.md §16.2)
    ReconnectRequest = 0x88,
}

/// <summary>docs/service/06-entity-lifecycle.md §6.5 — paired but the audio endpoint is absent when AudioAvailable is clear.</summary>
[Flags]
public enum StateSyncFlags : byte
{
    None = 0,
    Paired = 1,
    AudioAvailable = 2,
}

/// <summary>Audio endpoint direction carried by AudioName. Values mirror Core Audio's EDataFlow.</summary>
public enum AudioNameFlow : byte
{
    Render = 0,
    Capture = 1,
}

/// <summary>The Pod firmware's build (docs/pod/07-toolchain-build.md §7.2). Zero is Release, so a Pod or image that does not say counts as Release.</summary>
public enum PodBuildType : byte
{
    Release = 0,
    DevRelease = 1,
    Debug = 2,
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

[InlineArray(24)]
public struct AudioAlias
{
    private byte _element0;

    /// <summary>UTF-8, null-padded; truncated on a character boundary so no partial code point is ever sent.</summary>
    public static AudioAlias FromString(string value)
    {
        var result = default(AudioAlias);
        Span<byte> span = result;
        var encoder = Encoding.UTF8.GetEncoder();
        encoder.Convert(value, span, flush: true, out _, out _, out _);
        return result;
    }

    public static string ToString(in AudioAlias value)
    {
        ReadOnlySpan<byte> span = value;
        var length = span.IndexOf((byte)0);
        return Encoding.UTF8.GetString(length < 0 ? span : span[..length]);
    }
}

[InlineArray(24)]
public struct PodNameText
{
    private byte _element0;

    /// <summary>UTF-8, null-padded; truncated on a character boundary so no partial code point is ever sent.</summary>
    public static PodNameText FromString(string value)
    {
        var result = default(PodNameText);
        Span<byte> span = result;
        var encoder = Encoding.UTF8.GetEncoder();
        encoder.Convert(value, span, flush: true, out _, out _, out _);
        return result;
    }

    public static string ToString(in PodNameText value)
    {
        ReadOnlySpan<byte> span = value;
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

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct PodName : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.PodName;
    public static int PayloadSize => 24;
    public PodNameText Name;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct EnterLoader : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.EnterLoader;
    public static int PayloadSize => 0;
}

// ---------------------------------------------------------------- Pod -> Service

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct Handshake : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.Handshake;
    public static int PayloadSize => 6;
    public ushort ProtocolVersion;
    public FirmwareVersion FirmwareVersion;
    public PodBuildType BuildType;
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

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ResyncRequest : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.ResyncRequest;
    public static int PayloadSize => 0;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct EnterLoaderAck : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.EnterLoaderAck;
    public static int PayloadSize => 0;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ReconnectRequest : IControlMessage
{
    public static ControlMessageId Id => ControlMessageId.ReconnectRequest;
    public static int PayloadSize => 0;
}
