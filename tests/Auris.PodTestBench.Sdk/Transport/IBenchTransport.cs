using System.Text.Json.Serialization;
using Auris.Contracts.Protocol;

namespace Auris.PodTestBench.Transport;

[JsonConverter(typeof(JsonStringEnumConverter<PipeType>))]
public enum PipeType : byte
{
    Control = 0,
    Isochronous = 1,
    Bulk = 2,
    Interrupt = 3,
}

/// <summary>One endpoint of the Pod's interface.</summary>
public readonly record struct PipeInfo(byte Address, PipeType Type, ushort MaxPacketSize, byte Interval)
{
    public bool IsIn => (Address & 0x80) != 0;

    public override string ToString() => $"0x{Address:X2} {(IsIn ? "IN " : "OUT")} {Type,-9} max {MaxPacketSize} interval {Interval}";
}

/// <summary>What a transport can do beyond moving bytes on the control channel.</summary>
[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<TransportCapabilities>))]
public enum TransportCapabilities
{
    None = 0,

    /// <summary>USB descriptors and control transfers on endpoint 0.</summary>
    ControlTransfers = 1,

    /// <summary>The Bulk pair of the Data channel exists.</summary>
    DataChannel = 2,

    /// <summary>Pipes can be reset and aborted.</summary>
    PipeReset = 4,

    /// <summary>
    /// Not reading the control IN pipe leaves the Pod's transfer pending, as on USB, where a host with no read posted sends
    /// no IN token (docs/pod/02-usb-transport.md §2.7). False where a write can complete into a buffer instead.
    /// </summary>
    ReadStallsDevice = 8,
}

/// <summary>A USB setup packet for a transfer on endpoint 0.</summary>
public readonly record struct UsbSetupPacket(byte RequestType, byte Request, ushort Value, ushort Index, ushort Length)
{
    public bool IsIn => (RequestType & 0x80) != 0;
}

/// <summary>
/// The seam at the bottom of the SDK: one opened Pod, as raw pipes. Nothing above it knows which transport it has —
/// WinUSB to a real Pod, the debug pipe to a Virtual Pod, or a test fake. Reads and writes are one USB transfer each.
/// </summary>
/// <remarks>
/// A transport that has gone away (unplugged, disabled, the debug pipe broken) completes a pending or later
/// <see cref="ReadAsync"/> with 0 and completes <see cref="Closed"/>; a write then throws
/// <see cref="TransportClosedException"/>. Cancelling a read is how a caller stops reading; it throws
/// <see cref="OperationCanceledException"/> and leaves the transport open.
/// </remarks>
public interface IBenchTransport : IAsyncDisposable
{
    /// <summary><c>winusb</c>, <c>debug-pipe</c>, or a test's own name.</summary>
    string Kind { get; }

    /// <summary>The device interface path, or the pipe name.</summary>
    string Path { get; }

    PodIdentity Identity { get; }

    IReadOnlyList<PipeInfo> Pipes { get; }

    /// <summary>The Control channel's Interrupt pair (docs/pod/02-usb-transport.md §2.3).</summary>
    byte ControlIn { get; }

    byte ControlOut { get; }

    TransportCapabilities Capabilities { get; }

    /// <summary>Completes once the transport has gone away, for whatever reason.</summary>
    Task Closed { get; }

    /// <summary>Why it closed, once it has: the bench, the Pod gone, Windows taking the device back.</summary>
    string? ClosedReason { get; }

    ValueTask<int> ReadAsync(byte pipe, Memory<byte> buffer, CancellationToken cancellationToken);

    ValueTask WriteAsync(byte pipe, ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    /// <summary>A transfer on endpoint 0; returns the bytes moved. <paramref name="data"/> is the data stage either way.</summary>
    ValueTask<int> ControlTransferAsync(UsbSetupPacket setup, Memory<byte> data, CancellationToken cancellationToken);

    ValueTask ResetPipeAsync(byte pipe);

    /// <summary>Cancels every transfer outstanding on <paramref name="pipe"/>.</summary>
    ValueTask AbortPipeAsync(byte pipe);
}

/// <summary>The transport went away under an operation.</summary>
public sealed class TransportClosedException(string message) : IOException(message);
