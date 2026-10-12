using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware.Board;

namespace Auris.VirtualPod.Firmware.Core0;

/// <summary>
/// src/Auris.Pod/src/auris_link.c's Control channel: a 16-slot TX queue with one transfer in flight, dropping the NEWEST
/// frame when full (docs/pod/02-usb-transport.md §2.4), and the stall clock that is the Pod's only sign of a Service that
/// died without <c>ServiceStopping</c>. Core 0 only. The drop counts are dev-tools telemetry: paused while recording is
/// stopped, cleared by its Reset.
/// </summary>
public sealed class Link(IUsbPort port, IPodClock clock, Ipc.DiagControl diag)
{
    /// <summary><c>TX_QUEUE_DEPTH</c>.</summary>
    public const int TxQueueDepth = 16;

    private readonly Queue<byte[]> _queue = new(TxQueueDepth);
    private bool _busy;
    private long _inflightSinceMs;

    /// <summary>Raised for every frame handed to the endpoint — the moment it is on its way, not when it arrives.</summary>
    public event Action<byte[]>? Transmitting;

    public uint TxDropped { get; private set; }

    public uint TxDroppedSession { get; private set; }

    /// <summary>Everything still waiting plus the one in flight; zero means the host took everything sent.</summary>
    public int TxPending => _queue.Count;

    public uint TxStallMs => _busy ? (uint)Math.Max(0, clock.NowMs - _inflightSinceMs) : 0;

    /// <summary><c>auris_link_send</c>: false, without queueing, when the link is down or the queue is full.</summary>
    public bool Send(byte[] frame)
    {
        if (frame.Length is 0 or > ProtocolInfo.MaxFrameSize || !port.Ready)
        {
            return false;
        }

        if (_queue.Count >= TxQueueDepth)
        {
            if (diag.Recording)
            {
                TxDropped++;
                TxDroppedSession++;
            }

            return false;
        }

        _queue.Enqueue(frame);
        Kick();
        return true;
    }

    /// <summary>Keeps only the slot in flight, and restarts the stall clock: it belongs to the previous session.</summary>
    public void FlushTx()
    {
        if (_busy)
        {
            var inflight = _queue.Dequeue();
            _queue.Clear();
            _queue.Enqueue(inflight);
        }
        else
        {
            _queue.Clear();
        }

        _inflightSinceMs = clock.NowMs;
    }

    public void RestartStallClock() => _inflightSinceMs = clock.NowMs;

    public void BeginSessionDropCount() => TxDroppedSession = 0;

    /// <summary><c>auris_link_tx_dropped_reset</c>.</summary>
    public void ResetDropCounts() => (TxDropped, TxDroppedSession) = (0, 0);

    /// <summary><c>auris_xfer_cb</c> on the Control IN endpoint: the host took the head frame.</summary>
    public void OnInTransferComplete()
    {
        if (_queue.Count > 0)
        {
            _queue.Dequeue();
        }

        _busy = false;
        _inflightSinceMs = 0;
        Kick();
    }

    /// <summary><c>auris_reset</c>: a bus reset clears transport state, never the since-boot counters.</summary>
    public void ResetTransport()
    {
        _queue.Clear();
        _busy = false;
        _inflightSinceMs = 0;
        DataTxBusy = false;
    }

    // ---------------------------------------------------------------- the Data channel (Bulk), one packet at a time

    /// <summary>Raised for every Bulk packet handed to the endpoint.</summary>
    public event Action<byte[]>? DataTransmitting;

    /// <summary><c>auris_link_data_tx_busy</c>: a packet is waiting for the host. There is no abort.</summary>
    public bool DataTxBusy { get; private set; }

    /// <summary><c>auris_link_data_send</c>.</summary>
    public bool DataSend(byte[] packet)
    {
        if (packet.Length is 0 or > BulkProtocolInfo.PacketSize || DataTxBusy || !port.Ready)
        {
            return false;
        }

        DataTxBusy = true;
        DataTransmitting?.Invoke(packet);
        port.StartDataInTransfer(packet);
        return true;
    }

    /// <summary><c>auris_xfer_cb</c> on the Data IN endpoint: the host read the packet.</summary>
    public void OnDataInTransferComplete() => DataTxBusy = false;

    /// <summary>Called when the port becomes ready again (mount, resume): the firmware's next send or completion kicks.</summary>
    public void Kick()
    {
        if (_busy || _queue.Count == 0 || !port.Ready)
        {
            return;
        }

        _busy = true;
        _inflightSinceMs = clock.NowMs;
        var frame = _queue.Peek();
        Transmitting?.Invoke(frame);
        port.StartInTransfer(frame);
    }
}
