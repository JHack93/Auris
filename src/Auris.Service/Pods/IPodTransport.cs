using Auris.Contracts.Protocol;

namespace Auris.Service.Pods;

/// <summary>
/// Byte-level control-channel transport to one Pod (docs/service/09-debug-bridge.md §9).
/// Implementations: WinUSB, debug-bridge pipe (AURIS_DEBUG_BRIDGE builds), in-memory simulation.
/// Implementations must be genuinely asynchronous — no blocking calls wrapped in Task.Run (docs/service/04-concurrency.md §4.2).
/// </summary>
public interface IPodTransport : IAsyncDisposable
{
    /// <summary>
    /// How long a PodLink waits for the <see cref="Handshake"/> reply on this transport. Assigned by the discovery source
    /// that constructs the transport, never by PodLink (docs/service/16-pod-protocol.md §16.2).
    /// </summary>
    TimeSpan HandshakeTimeout { get; }

    /// <summary>
    /// Reads exactly one frame into <paramref name="buffer"/> (sized <see cref="PodTransport.ReadBufferSize"/>, one byte
    /// more than the largest valid frame, so an oversized message is observable as such). Returns 0 once the transport has
    /// closed. Zero-length packets/messages are not frames and are skipped by the transport, never returned.
    /// </summary>
    ValueTask<int> ReadFrameAsync(Memory<byte> buffer, CancellationToken cancellationToken);

    /// <summary>Writes one frame as a single packet/message of exactly <paramref name="frame"/>'s length.</summary>
    ValueTask WriteFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken);

    // ---------------------------------------------------------------- the Data channel (Bulk, docs/root/05-interoperability.md §5.3)

    // Deliberately no default implementations: a wrapper that forgot to forward these would silently hide the channel
    // (found 2026-10-13 on USB discovery's own wrapper). A transport without one says so with NoDataChannel.

    /// <summary>
    /// Whether this transport carries the Data channel right now. False for a transport that has none (the simulation, a
    /// debug-bridge client without its data pipe): PodLink then runs no Bulk transfer, and the Pod keeps its defaults.
    /// </summary>
    bool HasDataChannel { get; }

    /// <summary>
    /// Reads one Bulk IN packet (at most <see cref="BulkProtocolInfo.PacketSize"/> bytes) into <paramref name="buffer"/>.
    /// Returns 0 once the transport has closed. A cancelled read leaves nothing outstanding.
    /// </summary>
    ValueTask<int> ReadDataAsync(Memory<byte> buffer, CancellationToken cancellationToken);

    /// <summary>Writes one Bulk OUT packet of at most <see cref="BulkProtocolInfo.PacketSize"/> bytes.</summary>
    ValueTask WriteDataAsync(ReadOnlyMemory<byte> packet, CancellationToken cancellationToken);
}

/// <summary>What a transport with no Data channel answers to its members.</summary>
public static class NoDataChannel
{
    public static ValueTask<int> Read() => throw new NotSupportedException("This transport has no Data channel.");

    public static ValueTask Write() => throw new NotSupportedException("This transport has no Data channel.");
}

public static class PodTransport
{
    public const int ReadBufferSize = ProtocolInfo.MaxFrameSize + 1;
}

/// <summary>Callback surface a discovery source reports into (implemented by Pod Watcher).</summary>
public interface IPodDiscoverySink
{
    /// <summary>A Pod arrived. Ownership of <paramref name="transport"/> transfers to the sink.</summary>
    void OnPodArrived(string serial, IPodTransport transport);

    /// <summary>
    /// The Pod behind <paramref name="transport"/> is gone. Identified by transport, not only by serial, so the loss of a
    /// transport that was never attached (a duplicate serial, a connection racing a reconnect) cannot detach the live one.
    /// </summary>
    void OnPodDeparted(string serial, IPodTransport transport);

    /// <summary>
    /// The source named <paramref name="source"/> stopped working on its own and will report nothing more until it is
    /// restarted (docs/service/21-pipe-surface-audit.md §21). Raised from the error the source just observed, never by checking on it.
    /// </summary>
    void OnSourceFailed(string source, string error);
}

/// <summary>
/// One origin of Pods (docs/service/09-debug-bridge.md §9). Which sources exist is decided once, at DI composition —
/// nothing downstream ever asks whether a Pod is real or simulated.
/// </summary>
public interface IPodDiscoverySource
{
    string Name { get; }

    /// <summary>
    /// Registers for live notifications first, then reports every already-present Pod (docs/service/07-startup.md §7 step 2).
    /// The returned task completes once the initial enumeration has been reported.
    /// </summary>
    Task StartAsync(IPodDiscoverySink sink, CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Whether this source can repeat its enumeration on demand (docs/service/21-pipe-surface-audit.md §21). False by default: a source that cannot is
    /// reported as such by <c>re-enumerate</c> rather than silently doing nothing.
    /// </summary>
    bool CanReenumerate => false;

    /// <summary>
    /// Re-runs the docs/service/07-startup.md §7 step 2 enumeration against the sink registered at start, without restarting live notifications.
    /// Every arrival it reports is an idempotent upsert, so a Pod already attached is a no-op and only something the
    /// service missed actually changes anything. Completes once the re-enumeration has been processed, as
    /// <see cref="StartAsync"/> does.
    /// </summary>
    Task ReenumerateAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
