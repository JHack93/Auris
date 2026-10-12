#if AURIS_DEBUG_BRIDGE
using System.IO.Pipes;
using Auris.Service.Pods;

namespace Auris.Service.Discovery.DebugBridge;

/// <summary>
/// One Virtual Pod connection on the message-mode debug pipe (docs/service/09-debug-bridge.md §9). A message is a frame,
/// exactly as a USB packet is on real hardware; <see cref="Closed"/> is the connection-loss signal the discovery source
/// turns into a departure.
/// </summary>
internal sealed class DebugPipePodTransport(NamedPipeServerStream pipe, TimeSpan handshakeTimeout, string serial, DebugDataPipes? data = null) : IPodTransport
{
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TimeSpan HandshakeTimeout { get; } = handshakeTimeout;

    /// <summary>This Pod's data pipe is connected (docs/service/09-debug-bridge.md §9.2); a client without one has no Data channel.</summary>
    public bool HasDataChannel => Claim() is not null;

    // The data pipe this connection uses: the one held for its serial when first needed. Released on dispose only if it
    // is still that one, so a reconnecting Virtual Pod's newer pipe is never closed by the old connection.
    private NamedPipeServerStream? _claimed;

    private NamedPipeServerStream? Claim()
    {
        if (_claimed is { IsConnected: true })
        {
            return _claimed;
        }

        _claimed = data?.Get(serial);
        return _claimed;
    }

    public async ValueTask<int> ReadDataAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (data is null || Claim() is not { } dataPipe)
        {
            return 0;
        }

        try
        {
            while (true)
            {
                var read = await dataPipe.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    if (!dataPipe.IsConnected)
                    {
                        data.Release(serial, dataPipe);
                        return 0;
                    }

                    continue;
                }

                // One message is one packet; anything past the buffer could not have been one.
                var scratch = new byte[256];
                while (!dataPipe.IsMessageComplete && await dataPipe.ReadAsync(scratch, cancellationToken) > 0)
                {
                }

                return read;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            data.Release(serial, dataPipe);
            return 0;
        }
    }

    public async ValueTask WriteDataAsync(ReadOnlyMemory<byte> packet, CancellationToken cancellationToken)
    {
        if (data is null || Claim() is not { } dataPipe)
        {
            throw new IOException("The Virtual Pod has no data pipe.");
        }

        try
        {
            await dataPipe.WriteAsync(packet, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            data.Release(serial, dataPipe);
            throw new IOException("The Virtual Pod's data pipe disconnected.", ex);
        }
    }

    /// <summary>Completes once the connection is gone, whichever side ended it; a clean exit and a killed process look the same.</summary>
    public Task Closed => _closed.Task;

    public async ValueTask<int> ReadFrameAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                var read = await pipe.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    if (!pipe.IsConnected)
                    {
                        _closed.TrySetResult();
                        return 0;
                    }

                    continue; // zero-length message: not a frame
                }

                if (pipe.IsMessageComplete)
                {
                    return read;
                }

                // Longer than any valid frame: drop the rest of the message and hand back a length PodLink rejects.
                var scratch = new byte[256];
                while (!pipe.IsMessageComplete)
                {
                    if (await pipe.ReadAsync(scratch, cancellationToken) == 0 && !pipe.IsConnected)
                    {
                        _closed.TrySetResult();
                        return 0;
                    }
                }

                return buffer.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _closed.TrySetResult();
            return 0;
        }
    }

    public async ValueTask WriteFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
    {
        try
        {
            await pipe.WriteAsync(frame, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _closed.TrySetResult();
            throw new IOException("Virtual Pod disconnected.", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await pipe.DisposeAsync();
        if (_claimed is not null)
        {
            data?.Release(serial, _claimed); // the data pipe belongs to this connection: the Virtual Pod reconnects both
        }
        _closed.TrySetResult();
    }
}
#endif
