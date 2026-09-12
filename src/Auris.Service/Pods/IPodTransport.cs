namespace Auris.Service.Pods;

/// <summary>
/// Byte-level control-channel transport to one Pod (src/Auris.Service/CLAUDE.md §9).
/// Implementations: WinUSB (future), debug-bridge pipe (future, AURIS_DEBUG_BRIDGE), in-memory simulation.
/// Implementations must be genuinely asynchronous — no blocking calls wrapped in Task.Run (§4.2).
/// </summary>
public interface IPodTransport : IAsyncDisposable
{
    /// <summary>Reads exactly one frame into <paramref name="buffer"/>. Returns 0 when the transport has closed.</summary>
    ValueTask<int> ReadFrameAsync(Memory<byte> buffer, CancellationToken cancellationToken);

    ValueTask WriteFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken);
}

/// <summary>Callback surface a discovery source reports into (implemented by Pod Watcher).</summary>
public interface IPodDiscoverySink
{
    /// <summary>A Pod arrived. Ownership of <paramref name="transport"/> transfers to the sink.</summary>
    void OnPodArrived(string serial, IPodTransport transport);

    void OnPodDeparted(string serial);
}

/// <summary>
/// One origin of Pods (src/Auris.Service/CLAUDE.md §9). Which sources exist is decided once, at DI composition —
/// nothing downstream ever asks whether a Pod is real or simulated.
/// </summary>
public interface IPodDiscoverySource
{
    string Name { get; }

    /// <summary>
    /// Registers for live notifications first, then reports every already-present Pod (§7 step 2).
    /// The returned task completes once the initial enumeration has been reported.
    /// </summary>
    Task StartAsync(IPodDiscoverySink sink, CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken);
}
