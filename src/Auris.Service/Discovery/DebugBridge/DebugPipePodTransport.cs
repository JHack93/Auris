#if AURIS_DEBUG_BRIDGE
using System.IO.Pipes;
using Auris.Service.Pods;

namespace Auris.Service.Discovery.DebugBridge;

/// <summary>
/// One Virtual Pod connection on the message-mode debug pipe (docs/service/09-debug-bridge.md §9). A message is a frame,
/// exactly as a USB packet is on real hardware; <see cref="Closed"/> is the connection-loss signal the discovery source
/// turns into a departure.
/// </summary>
internal sealed class DebugPipePodTransport(NamedPipeServerStream pipe, TimeSpan handshakeTimeout) : IPodTransport
{
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TimeSpan HandshakeTimeout { get; } = handshakeTimeout;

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
        _closed.TrySetResult();
    }
}
#endif
