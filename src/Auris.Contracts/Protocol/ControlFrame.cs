using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Auris.Contracts.Protocol;

/// <summary>
/// Generic encode/decode of control-channel frames: <c>[id:1][payload]</c>, never padded (docs/service/16-pod-protocol.md §16.1).
/// Works for any <see cref="IControlMessage"/> struct, so it does not need regenerating when the schema changes.
/// </summary>
public static class ControlFrame
{
    static ControlFrame()
    {
        // docs/root/05-interoperability.md §5.4: little-endian is a contract property, not a compiler default.
        if (!BitConverter.IsLittleEndian)
        {
            throw new PlatformNotSupportedException("The Auris control-channel protocol requires a little-endian host.");
        }
    }

    public static int SizeOf<T>()
        where T : unmanaged, IControlMessage =>
        ProtocolInfo.HeaderSize + T.PayloadSize;

    /// <summary>Writes exactly <see cref="SizeOf{T}"/> bytes and returns that length.</summary>
    public static int Encode<T>(in T message, Span<byte> destination)
        where T : unmanaged, IControlMessage
    {
        var size = SizeOf<T>();
        if (destination.Length < size)
        {
            throw new ArgumentException($"Destination must be at least {size} bytes for {T.Id}.", nameof(destination));
        }

        destination[0] = (byte)T.Id;
        if (T.PayloadSize > 0)
        {
            MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in message))[..T.PayloadSize].CopyTo(destination[ProtocolInfo.HeaderSize..]);
        }

        return size;
    }

    public static byte[] Encode<T>(in T message)
        where T : unmanaged, IControlMessage
    {
        var frame = new byte[SizeOf<T>()];
        Encode(in message, frame);
        return frame;
    }

    /// <summary>
    /// Validates the length bounds and reads a known message ID. Does not validate the payload length for that ID —
    /// <see cref="TryDecode{T}"/> does, so an unknown ID and a malformed known message stay distinguishable.
    /// </summary>
    public static bool TryReadId(ReadOnlySpan<byte> frame, out ControlMessageId id)
    {
        if (frame.Length is < ProtocolInfo.HeaderSize or > ProtocolInfo.MaxFrameSize)
        {
            id = default;
            return false;
        }

        id = (ControlMessageId)frame[0];
        return Enum.IsDefined(id);
    }

    /// <summary>Succeeds only for the matching ID and the exact payload length.</summary>
    public static bool TryDecode<T>(ReadOnlySpan<byte> frame, out T message)
        where T : unmanaged, IControlMessage
    {
        message = default;
        if (frame.Length != SizeOf<T>() || frame[0] != (byte)T.Id)
        {
            return false;
        }

        if (T.PayloadSize > 0)
        {
            frame[ProtocolInfo.HeaderSize..].CopyTo(MemoryMarshal.AsBytes(new Span<T>(ref message)));
        }

        return true;
    }

    /// <summary>
    /// Reads the protocol version out of a <see cref="Handshake"/> frame of any length that still contains it. The version is
    /// pinned as the first field forever and later fields are append-only (docs/service/16-pod-protocol.md §16.2), so this works for any past or future
    /// Pod — which is exactly what lets a mismatched Pod be told <see cref="HandshakeRejected"/> instead of looking malformed.
    /// </summary>
    public static bool TryReadHandshakeVersion(ReadOnlySpan<byte> frame, out ushort protocolVersion)
    {
        if (frame.Length is < ProtocolInfo.HeaderSize + sizeof(ushort) or > ProtocolInfo.MaxFrameSize
            || frame[0] != (byte)ControlMessageId.Handshake)
        {
            protocolVersion = 0;
            return false;
        }

        protocolVersion = BinaryPrimitives.ReadUInt16LittleEndian(frame[ProtocolInfo.HeaderSize..]);
        return true;
    }
}
