using System.Runtime.InteropServices;

namespace Auris.Contracts.Protocol;

/// <summary>
/// Generic encode/decode of fixed-size control-channel frames: <c>[id:1][payload, zero-padded]</c>.
/// Works for any <see cref="IControlMessage"/> struct, so it does not need regenerating when the schema changes.
/// </summary>
public static class ControlFrame
{
    static ControlFrame()
    {
        // Root CLAUDE.md §5.4: little-endian is a contract property, not a compiler default.
        if (!BitConverter.IsLittleEndian)
        {
            throw new PlatformNotSupportedException("The Auris control-channel protocol requires a little-endian host.");
        }
    }

    public static int Encode<T>(in T message, Span<byte> frame)
        where T : unmanaged, IControlMessage
    {
        if (frame.Length < ProtocolInfo.FrameSize)
        {
            throw new ArgumentException($"Frame buffer must be at least {ProtocolInfo.FrameSize} bytes.", nameof(frame));
        }

        frame = frame[..ProtocolInfo.FrameSize];
        frame.Clear();
        frame[0] = (byte)T.Id;
        MemoryMarshal.Write(frame[ProtocolInfo.HeaderSize..], in message);
        return ProtocolInfo.FrameSize;
    }

    /// <summary>Validates frame length and reads the message ID. Does not validate that the ID is known.</summary>
    public static bool TryReadId(ReadOnlySpan<byte> frame, out ControlMessageId id)
    {
        if (frame.Length != ProtocolInfo.FrameSize)
        {
            id = default;
            return false;
        }

        id = (ControlMessageId)frame[0];
        return Enum.IsDefined(id);
    }

    public static bool TryDecode<T>(ReadOnlySpan<byte> frame, out T message)
        where T : unmanaged, IControlMessage
    {
        if (frame.Length != ProtocolInfo.FrameSize || frame[0] != (byte)T.Id)
        {
            message = default;
            return false;
        }

        message = MemoryMarshal.Read<T>(frame[ProtocolInfo.HeaderSize..]);
        return true;
    }
}
