using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware.Board;
using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod.Firmware.Core0;

/// <summary>
/// src/Auris.Pod/src/bulk_transfer.c: a Bulk transfer from its header to its reply — receive, adopt, echo — with the idle
/// timeouts (receive, send) and the refusals at the header (unknown kind, too long), whose payload is drained before the
/// refusal goes out. bulk_transfer.h explains the design. Core 0 only.
/// </summary>
public sealed class BulkTransfer(PodState state, Link link, Tunables tunables, TunableSet set, IPodClock clock, IPodTrace trace)
{
    private enum Phase
    {
        Idle,
        Receiving,
        Draining,
        Replying,
    }

    private Phase _phase;
    private long _deadlineMs;

    private ushort _rxSeq;
    private uint _rxCrc;
    private int _rxExpected;
    private readonly List<byte> _rx = [];

    private byte[] _tx = [];
    private int _txSent;
    private bool _replyEndsWait;

    private BulkKind _refusalKind;
    private BulkStatus _refusalStatus;

    /// <summary>Set by <see cref="ControlLink"/>: a transfer begins and ends there too.</summary>
    internal ControlLink? Control { get; set; }

    /// <summary><c>on_packet</c>: one Bulk OUT transfer.</summary>
    public void OnPacket(ReadOnlySpan<byte> data)
    {
        switch (_phase)
        {
            case Phase.Receiving:
                if (data.Length > _rxExpected - _rx.Count)
                {
                    trace.Write(TraceSource.Core0, "bulk", "stream longer than its header said");
                    ReplyEcho(BulkStatus.BadLength, endsWait: true);
                    return;
                }

                _rx.AddRange(data);
                if (_rx.Count == _rxExpected)
                {
                    FinishReceive();
                    return;
                }

                RestartClock(tunables.BulkReceiveTimeoutMs);
                return;

            case Phase.Draining:
                if (data.Length >= _rxExpected)
                {
                    _phase = Phase.Idle;
                    SendRefusal();
                    return;
                }

                _rxExpected -= data.Length;
                RestartClock(tunables.BulkReceiveTimeoutMs);
                return;

            case Phase.Replying:
                if (_replyEndsWait)
                {
                    EndWait(replied: false);
                }

                _phase = Phase.Idle;
                break;
        }

        if (state.LinkState != PodLinkState.Active || state.BusSuspended)
        {
            trace.Write(TraceSource.Core0, "bulk", "packet outside a live session ignored");
            return;
        }

        OnHeader(data);
    }

    /// <summary>The host read the Bulk IN packet in flight.</summary>
    public void OnPacketRead() => SendNext();

    /// <summary><c>bulk_transfer_abort</c>.</summary>
    public void Abort()
    {
        _phase = Phase.Idle;
        state.SetTransferBusy(false);
    }

    /// <summary><c>bulk_transfer_poll</c>.</summary>
    public void Poll()
    {
        if (_phase == Phase.Idle)
        {
            return;
        }

        if (state.LinkState != PodLinkState.Active || state.BusSuspended)
        {
            trace.Write(TraceSource.Core0, "bulk", "transfer dropped: the session or the bus went away");
            Abort();
            return;
        }

        if (clock.NowMs < _deadlineMs)
        {
            return;
        }

        var phase = _phase;
        _phase = Phase.Idle;
        trace.Write(TraceSource.Core0, "bulk", $"timed out while {phase.ToString().ToLowerInvariant()}");
        switch (phase)
        {
            case Phase.Draining:
                SendRefusal();
                break;
            case Phase.Receiving:
                EndWait(replied: false);
                break;
            case Phase.Replying when _replyEndsWait:
                EndWait(replied: false);
                break;
        }
    }

    private void OnHeader(ReadOnlySpan<byte> data)
    {
        if (!BulkCodec.TryReadHeader(data, out var header))
        {
            trace.Write(TraceSource.Core0, "bulk", $"{data.Length} bytes: shorter than a header, ignored");
            return;
        }

        _rxSeq = header.Seq;
        _rxCrc = header.Crc32;
        var carried = data.Length - BulkProtocolInfo.HeaderSize;
        trace.Write(TraceSource.Core0, "bulk", $"header {header.Kind} seq={header.Seq} length={header.Length}");

        if (header.Kind != BulkKind.TunablesSet)
        {
            Refuse((BulkKind)((byte)header.Kind | 0x80), BulkStatus.Unsupported, header.Length, carried);
            return;
        }

        if (header.Length > BulkProtocolInfo.TunablesSetMaxLength || carried > header.Length)
        {
            Refuse(BulkKind.TunablesEcho, BulkStatus.BadLength, header.Length, carried);
            return;
        }

        Control?.OnTransferBegin();
        state.SetTransferBusy(true);

        _rx.Clear();
        _rx.AddRange(data[BulkProtocolInfo.HeaderSize..]);
        _rxExpected = (int)header.Length;
        if (_rx.Count == _rxExpected)
        {
            FinishReceive();
            return;
        }

        _phase = Phase.Receiving;
        RestartClock(tunables.BulkReceiveTimeoutMs);
    }

    private void FinishReceive()
    {
        var payload = _rx.ToArray();
        var status = BulkCodec.Crc32(payload) == _rxCrc ? set.Apply(payload) : BulkStatus.BadCrc;
        trace.Write(TraceSource.Core0, "bulk", $"tunables set: {status}");
        ReplyEcho(status, endsWait: true);
    }

    private void Refuse(BulkKind replyKind, BulkStatus status, uint declared, int carried)
    {
        _refusalKind = replyKind;
        _refusalStatus = status;
        if (declared <= carried)
        {
            SendRefusal();
            return;
        }

        _rxExpected = (int)Math.Min(declared - (uint)carried, int.MaxValue);
        _phase = Phase.Draining;
        RestartClock(tunables.BulkReceiveTimeoutMs);
    }

    private void SendRefusal()
    {
        if (_refusalKind == BulkKind.TunablesEcho)
        {
            ReplyEcho(_refusalStatus, endsWait: false);
            return;
        }

        StartReply(_refusalKind, _refusalStatus, [], endsWait: false);
    }

    private void ReplyEcho(BulkStatus status, bool endsWait) =>
        StartReply(BulkKind.TunablesEcho, status, set.WriteEcho(), endsWait);

    private void StartReply(BulkKind kind, BulkStatus status, byte[] payload, bool endsWait)
    {
        _tx = BulkCodec.Frame(kind, status, _rxSeq, payload);
        _txSent = 0;
        _replyEndsWait = endsWait;
        _phase = Phase.Replying;
        RestartClock(tunables.BulkSendTimeoutMs);
        SendNext();
    }

    private void SendNext()
    {
        if (_phase != Phase.Replying || link.DataTxBusy)
        {
            return;
        }

        if (_txSent >= _tx.Length)
        {
            _phase = Phase.Idle;
            if (_replyEndsWait)
            {
                EndWait(replied: true);
            }

            return;
        }

        var chunk = _tx.AsSpan(_txSent, Math.Min(_tx.Length - _txSent, BulkProtocolInfo.PacketSize)).ToArray();
        if (link.DataSend(chunk))
        {
            _txSent += chunk.Length;
            RestartClock(tunables.BulkSendTimeoutMs);
        }
    }

    private void EndWait(bool replied)
    {
        if (!state.TransferBusy)
        {
            return;
        }

        state.SetTransferBusy(false);
        Control?.OnTransferEnd(replied);
    }

    private void RestartClock(int timeoutMs) => _deadlineMs = clock.NowMs + timeoutMs;
}
