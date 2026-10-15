#if AURIS_DEBUG_BRIDGE
using System.IO.Pipes;

namespace Auris.Service.Discovery.DebugBridge;

/// <summary>
/// The debug bridge's Data channel pipes, by serial (docs/service/09-debug-bridge.md §9.2): a Virtual Pod connects its data pipe
/// before its control pipe, and the control connection's transport finds it here when a transfer runs. One per serial;
/// a newer connection replaces an older one.
/// </summary>
internal sealed class DebugDataPipes
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, NamedPipeServerStream> _pipes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskCompletionSource> _waiters = new(StringComparer.Ordinal);

    public void Attach(string serial, NamedPipeServerStream pipe)
    {
        NamedPipeServerStream? replaced;
        TaskCompletionSource? waiter;
        lock (_gate)
        {
            _pipes.TryGetValue(serial, out replaced);
            _pipes[serial] = pipe;
            _waiters.Remove(serial, out waiter);
        }

        replaced?.Dispose();
        waiter?.TrySetResult();
    }

    /// <summary>
    /// Completes once a connected data pipe is held for <paramref name="serial"/> — at once if one already is. A control
    /// connection whose preamble says its data pipe came first waits here, so the Pod never arrives without it.
    /// </summary>
    public Task WaitForAsync(string serial, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_pipes.TryGetValue(serial, out var pipe) && pipe.IsConnected)
            {
                return Task.CompletedTask;
            }

            if (!_waiters.TryGetValue(serial, out var waiter))
            {
                waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters[serial] = waiter;
            }

            return waiter.Task.WaitAsync(cancellationToken);
        }
    }

    public NamedPipeServerStream? Get(string serial)
    {
        lock (_gate)
        {
            return _pipes.TryGetValue(serial, out var pipe) && pipe.IsConnected ? pipe : null;
        }
    }

    /// <summary>Drops <paramref name="pipe"/> if it is still the one held for <paramref name="serial"/>, and closes it.</summary>
    public void Release(string serial, NamedPipeServerStream? pipe = null)
    {
        NamedPipeServerStream? released = null;
        lock (_gate)
        {
            if (_pipes.TryGetValue(serial, out var held) && (pipe is null || ReferenceEquals(held, pipe)))
            {
                _pipes.Remove(serial);
                released = held;
            }
        }

        released?.Dispose();
    }

    public void ReleaseAll()
    {
        NamedPipeServerStream[] all;
        lock (_gate)
        {
            all = [.. _pipes.Values];
            _pipes.Clear();
        }

        foreach (var pipe in all)
        {
            pipe.Dispose();
        }
    }
}
#endif
