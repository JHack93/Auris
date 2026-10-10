using System.Threading.Channels;
using Auris.Contracts.Protocol;
using Auris.PodTestBench.Transport;

namespace Auris.PodTestBench.Tests;

/// <summary>
/// A transport whose far end is the test: <see cref="Deliver"/> is a transfer from the Pod, <see cref="Written"/> what
/// the bench sent. A read is pending only while the bench reads, which <see cref="ReadPending"/> exposes.
/// </summary>
internal sealed class FakeTransport : IBenchTransport
{
    private readonly Channel<byte[]> _inbound = Channel.CreateUnbounded<byte[]>();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _readsPending;

    public string Kind => "fake";

    public string Path => "fake";

    public PodIdentity Identity { get; } = new(PodIdentityPolicy.VendorId, PodIdentityPolicy.ProductId, "FAKE-1");

    public IReadOnlyList<PipeInfo> Pipes { get; } =
    [
        new(0x01, PipeType.Interrupt, 64, 1),
        new(0x81, PipeType.Interrupt, 64, 1),
        new(0x02, PipeType.Bulk, 64, 0),
        new(0x82, PipeType.Bulk, 64, 0),
    ];

    public byte ControlIn => 0x81;

    public byte ControlOut => 0x01;

    public TransportCapabilities Capabilities => TransportCapabilities.DataChannel | TransportCapabilities.ReadStallsDevice;

    public Task Closed => _closed.Task;

    public string? ClosedReason => _closed.Task.IsCompleted ? "the fake Pod is gone" : null;

    public List<(byte Pipe, byte[] Bytes)> Written { get; } = [];

    /// <summary>Answers each write, as a Pod would; called on the writer's thread.</summary>
    public Action<FakeTransport, byte[]>? OnWrite { get; set; }

    public bool ReadPending => Volatile.Read(ref _readsPending) > 0;

    public void Deliver(params byte[][] transfers)
    {
        foreach (var transfer in transfers)
        {
            _inbound.Writer.TryWrite(transfer);
        }
    }

    public void Close() => _closed.TrySetResult();

    public async ValueTask<int> ReadAsync(byte pipe, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (pipe != ControlIn)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        Interlocked.Increment(ref _readsPending);
        try
        {
            var read = _inbound.Reader.ReadAsync(cancellationToken).AsTask();
            if (await Task.WhenAny(read, _closed.Task) != read)
            {
                return 0;
            }

            var transfer = await read;
            transfer.CopyTo(buffer);
            return transfer.Length;
        }
        finally
        {
            Interlocked.Decrement(ref _readsPending);
        }
    }

    public ValueTask WriteAsync(byte pipe, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        if (_closed.Task.IsCompleted)
        {
            throw new TransportClosedException("the fake Pod is gone");
        }

        var bytes = data.ToArray();
        lock (Written)
        {
            Written.Add((pipe, bytes));
        }

        OnWrite?.Invoke(this, bytes);
        return ValueTask.CompletedTask;
    }

    public ValueTask<int> ControlTransferAsync(UsbSetupPacket setup, Memory<byte> data, CancellationToken cancellationToken) => ValueTask.FromResult(0);

    public ValueTask ResetPipeAsync(byte pipe) => ValueTask.CompletedTask;

    public ValueTask AbortPipeAsync(byte pipe) => ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        Close();
        return ValueTask.CompletedTask;
    }

    public static byte[] Handshake(ushort protocol = ProtocolInfo.Version, PodBuildType build = PodBuildType.DevRelease) =>
        ControlFrame.Encode(new Handshake { ProtocolVersion = protocol, FirmwareVersion = new FirmwareVersion(0, 8, 0), BuildType = build });
}
