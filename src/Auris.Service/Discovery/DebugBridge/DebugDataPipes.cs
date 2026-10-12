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

    public void Attach(string serial, NamedPipeServerStream pipe)
    {
        NamedPipeServerStream? replaced;
        lock (_gate)
        {
            _pipes.TryGetValue(serial, out replaced);
            _pipes[serial] = pipe;
        }

        replaced?.Dispose();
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
