using System.IO.Pipes;
using System.Threading.Channels;
using Auris.Contracts.DebugBridge;
using Auris.Contracts.Protocol;

namespace Auris.VirtualPod.Client;

/// <summary>
/// One Virtual Pod's connection to Auris Service's debug bridge (docs/service/09-debug-bridge.md §9). Sends the preamble on
/// connect, then exposes the raw control channel: every inbound frame is delivered as-is, every outbound frame is exactly
/// what the caller asked for. Nothing is ever sent automatically.
/// </summary>
public sealed class VirtualPodConnection : IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly NamedPipeClientStream? _dataPipe;
    private readonly Channel<ReceivedFrame> _frames = Channel.CreateUnbounded<ReceivedFrame>(new UnboundedChannelOptions { SingleWriter = true });
    private readonly Channel<byte[]> _packets = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleWriter = true });
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Task _readLoop;
    private readonly Task _dataReadLoop = Task.CompletedTask;

    private VirtualPodConnection(NamedPipeClientStream pipe, NamedPipeClientStream? dataPipe, PodIdentity identity)
    {
        _pipe = pipe;
        _dataPipe = dataPipe;
        Identity = identity;
        _readLoop = Task.Run(ReadLoopAsync);
        if (dataPipe is not null)
        {
            _dataReadLoop = Task.Run(() => DataReadLoopAsync(dataPipe));
        }
        else
        {
            _packets.Writer.TryComplete();
        }
    }

    public PodIdentity Identity { get; }

    /// <summary>Inbound frames in arrival order. Completes when the connection is gone.</summary>
    public ChannelReader<ReceivedFrame> Frames => _frames.Reader;

    /// <summary>Inbound Bulk packets (docs/service/09-debug-bridge.md §9.2), in arrival order; empty and complete without a data pipe.</summary>
    public ChannelReader<byte[]> DataPackets => _packets.Reader;

    /// <summary>Completes when the connection is gone, whichever side closed it.</summary>
    public Task Disconnected => _readLoop;

    /// <param name="commandPipeName">Auris Service's command pipe name; the debug pipe name is derived from it.</param>
    /// <param name="withDataChannel">
    /// Also connect the data pipe, before the control preamble as Virtual Pod does, so Service sees a Pod with a Data
    /// channel and runs its Bulk transfer (docs/root/05-interoperability.md §5.3) — which this client must then answer by hand.
    /// </param>
    public static async Task<VirtualPodConnection> ConnectAsync(
        string commandPipeName,
        PodIdentity identity,
        TimeSpan? connectTimeout = null,
        CancellationToken cancellationToken = default,
        bool withDataChannel = false)
    {
        var preamble = DebugBridgeProtocol.EncodePreamble(identity);
        var pipe = new NamedPipeClientStream(".", DebugBridgeProtocol.PipeNameFor(commandPipeName), PipeDirection.InOut, PipeOptions.Asynchronous);
        NamedPipeClientStream? dataPipe = null;
        try
        {
            await pipe.ConnectAsync(connectTimeout ?? TimeSpan.FromSeconds(5), cancellationToken);
            pipe.ReadMode = PipeTransmissionMode.Message;
            if (withDataChannel)
            {
                dataPipe = new NamedPipeClientStream(".", DebugBridgeProtocol.DataPipeNameFor(commandPipeName), PipeDirection.InOut, PipeOptions.Asynchronous);
                await dataPipe.ConnectAsync(connectTimeout ?? TimeSpan.FromSeconds(5), cancellationToken);
                dataPipe.ReadMode = PipeTransmissionMode.Message;
                await dataPipe.WriteAsync(preamble, cancellationToken);
            }

            await pipe.WriteAsync(DebugBridgeProtocol.EncodePreamble(identity, withDataPipe: dataPipe is not null), cancellationToken);
        }
        catch
        {
            await pipe.DisposeAsync();
            if (dataPipe is not null)
            {
                await dataPipe.DisposeAsync();
            }

            throw;
        }

        return new VirtualPodConnection(pipe, dataPipe, identity);
    }

    /// <summary>One Bulk packet onto the data pipe, exactly these bytes.</summary>
    public async ValueTask SendDataAsync(ReadOnlyMemory<byte> packet, CancellationToken cancellationToken = default)
    {
        if (_dataPipe is null)
        {
            throw new InvalidOperationException("Connected without a data pipe.");
        }

        await _dataPipe.WriteAsync(packet, cancellationToken);
    }

    public static Task<VirtualPodConnection> ConnectAsync(string commandPipeName, string serial, CancellationToken cancellationToken = default) =>
        ConnectAsync(commandPipeName, new PodIdentity(PodIdentityPolicy.VendorId, PodIdentityPolicy.ProductId, serial), null, cancellationToken);

    public ValueTask SendAsync<T>(T message, CancellationToken cancellationToken = default)
        where T : unmanaged, IControlMessage =>
        SendRawAsync(ControlFrame.Encode(in message), cancellationToken);

    /// <summary>Exactly these bytes as one message — including malformed ones, deliberately (docs/service/09-debug-bridge.md §9).</summary>
    public async ValueTask SendRawAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await _pipe.WriteAsync(frame, cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _pipe.DisposeAsync();
        if (_dataPipe is not null)
        {
            await _dataPipe.DisposeAsync();
        }

        await _readLoop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await _dataReadLoop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _writeGate.Dispose();
    }

    private async Task DataReadLoopAsync(NamedPipeClientStream pipe)
    {
        var buffer = new byte[BulkProtocolInfo.PacketSize + 1];
        try
        {
            while (true)
            {
                var read = await pipe.ReadAsync(buffer);
                if (read == 0)
                {
                    if (!pipe.IsConnected)
                    {
                        return;
                    }

                    continue;
                }

                _packets.Writer.TryWrite(buffer.AsSpan(0, read).ToArray());
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        finally
        {
            _packets.Writer.TryComplete();
        }
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[ProtocolInfo.MaxFrameSize + 1];
        try
        {
            while (true)
            {
                var read = await _pipe.ReadAsync(buffer);
                if (read == 0)
                {
                    if (!_pipe.IsConnected)
                    {
                        return;
                    }

                    continue;
                }

                var frame = buffer.AsSpan(0, read).ToArray();
                while (!_pipe.IsMessageComplete && await _pipe.ReadAsync(buffer) > 0)
                {
                    // Oversized message: keep the prefix, discard the rest.
                }

                _frames.Writer.TryWrite(new ReceivedFrame(frame));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        finally
        {
            _frames.Writer.TryComplete();
        }
    }
}

/// <summary>One inbound message, kept as raw bytes so a malformed frame is still observable.</summary>
public sealed record ReceivedFrame(byte[] Bytes)
{
    public ControlMessageId? Id => ControlFrame.TryReadId(Bytes, out var id) ? id : null;

    public bool Is<T>()
        where T : unmanaged, IControlMessage =>
        Id == T.Id;

    public bool TryDecode<T>(out T message)
        where T : unmanaged, IControlMessage =>
        ControlFrame.TryDecode(Bytes, out message);

    public override string ToString() => ControlFrameFormatter.Describe(Bytes);
}
