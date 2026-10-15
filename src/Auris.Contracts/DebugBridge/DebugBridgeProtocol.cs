using System.Buffers.Binary;
using System.Text;
using Auris.Contracts.Protocol;

namespace Auris.Contracts.DebugBridge;

/// <summary>
/// The debug bridge's own framing around the control channel (docs/service/09-debug-bridge.md §9). Not part of the
/// control-channel catalog: the preamble is the debug-pipe analog of the USB descriptor read at real hardware arrival,
/// and PodLink never sees it. Shared here only so Auris Service and Virtual Pod cannot drift apart.
/// </summary>
public static class DebugBridgeProtocol
{
    /// <summary>
    /// The debug pipe name is a fixed suffix of the command pipe name, so a development instance and an installed
    /// service each get their own bridge (docs/service/07-startup.md §7 step 0) without a separately configured name.
    /// </summary>
    public const string PipeNameSuffix = ".VirtualPod";

    // Preamble layout (PROVISIONAL — byte layout not yet agreed, see docs/service/15-implementation.md §15.3):
    //   VendorId:u16 LE | ProductId:u16 LE | SerialLength:u8 | Serial: SerialLength bytes UTF-8 | [Flags:u8]
    // sent as the first message on the message-mode pipe, before any control-channel frame. Flags is optional: absent
    // means none, so a client that predates it (the Pod test bench) needs no change.
    private const int FixedPreambleSize = sizeof(ushort) + sizeof(ushort) + sizeof(byte);

    // Flags bit 0, control pipe only: this connection's data pipe is connected too, so Service waits for it before the
    // Pod arrives — two pipes are accepted independently, and the client's write order does not survive that.
    private const byte DataPipeFlag = 0x01;

    /// <summary>Upper bound of one preamble message.</summary>
    public const int MaxPreambleSize = FixedPreambleSize + byte.MaxValue + sizeof(byte);

    /// <summary>
    /// The Data channel (Bulk) travels on a second pipe of its own, a fully parallel channel as on the device: same
    /// preamble, then one message per Bulk packet (at most 64 bytes), each direction. Paired with the control pipe by the
    /// serial in its preamble. A Virtual Pod with no data pipe connected is a Pod whose Bulk IN is never read.
    /// </summary>
    public const string DataPipeNameSuffix = ".VirtualPod.Data";

    public static string PipeNameFor(string commandPipeName) => commandPipeName + PipeNameSuffix;

    public static string DataPipeNameFor(string commandPipeName) => commandPipeName + DataPipeNameSuffix;

    /// <param name="withDataPipe">On the control pipe: this client connected its data pipe first (docs/service/09-debug-bridge.md §9.2).</param>
    public static byte[] EncodePreamble(in PodIdentity identity, bool withDataPipe = false)
    {
        var serial = Encoding.UTF8.GetBytes(identity.Serial);
        if (serial.Length > byte.MaxValue)
        {
            throw new ArgumentException($"Serial must encode to at most {byte.MaxValue} UTF-8 bytes.", nameof(identity));
        }

        var preamble = new byte[FixedPreambleSize + serial.Length + (withDataPipe ? 1 : 0)];
        BinaryPrimitives.WriteUInt16LittleEndian(preamble, identity.VendorId);
        BinaryPrimitives.WriteUInt16LittleEndian(preamble.AsSpan(2), identity.ProductId);
        preamble[4] = (byte)serial.Length;
        serial.CopyTo(preamble.AsSpan(FixedPreambleSize));
        if (withDataPipe)
        {
            preamble[^1] = DataPipeFlag;
        }

        return preamble;
    }

    /// <summary>Structural decode only; whether the identity is an Auris Pod is <see cref="PodIdentityPolicy"/>'s decision.</summary>
    public static bool TryDecodePreamble(ReadOnlySpan<byte> message, out PodIdentity identity) =>
        TryDecodePreamble(message, out identity, out _);

    /// <inheritdoc cref="TryDecodePreamble(ReadOnlySpan{byte}, out PodIdentity)"/>
    public static bool TryDecodePreamble(ReadOnlySpan<byte> message, out PodIdentity identity, out bool withDataPipe)
    {
        identity = default;
        withDataPipe = false;
        if (message.Length < FixedPreambleSize)
        {
            return false;
        }

        var serialEnd = FixedPreambleSize + message[4];
        if (message.Length != serialEnd && message.Length != serialEnd + 1)
        {
            return false;
        }

        if (message.Length > serialEnd)
        {
            withDataPipe = (message[serialEnd] & DataPipeFlag) != 0;
        }

        string serial;
        try
        {
            serial = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(message[FixedPreambleSize..serialEnd]);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        identity = new PodIdentity(
            BinaryPrimitives.ReadUInt16LittleEndian(message),
            BinaryPrimitives.ReadUInt16LittleEndian(message[2..]),
            serial);
        return true;
    }
}
