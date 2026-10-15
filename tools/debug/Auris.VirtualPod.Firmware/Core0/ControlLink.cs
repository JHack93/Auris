using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware.Board;
using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod.Firmware.Core0;

/// <summary>
/// src/Auris.Pod/src/control_link.c, line for line in behaviour: framing, the inbound handlers, the bracket and swallow
/// rules, the two-phase resync (docs/pod/02-usb-transport.md §2.8), lazy Service-death detection (docs/service/16-pod-protocol.md
/// §16.5), the bus callbacks (§2.7), the loader entry (docs/pod/10-firmware-update.md §10.2) and the hooks a Bulk
/// transfer opens and closes with (<see cref="BulkTransfer"/>). The comments that
/// explain each rule live in the C file; this one cites them rather than restating them. Core 0 only.
/// </summary>
public sealed class ControlLink
{
    private readonly PodState _state;
    private readonly Link _link;
    private readonly Tunables _tunables;
    private readonly PodIdentityInfo _identity;
    private readonly IPodClock _clock;
    private readonly IPodChip _chip;
    private readonly EventRing<IntentEvent> _intents;
    private readonly EventRing<InjectEvent> _injections;
    private readonly Mailbox<DiagState> _diag;
    private readonly DiagControl _diagControl;
    private readonly IPodTrace _trace;
    private readonly BulkTransfer _bulk;

    private bool _bracketOpen;
    private BracketKind _bracketKind;
    private bool _swallowUntilChangeStart;
    private ResyncPhase _resyncPhase;
    private long _resyncDeadlineMs;
    private bool _resyncAwaitDelivery;
    // The dev-tools telemetry (control_link.c, POD_DEV_TOOLS): recorded only by a dev build, and only while recording.
    private uint _rxCount;
    private long _lastRxMs;
    private ControlMessageId? _lastRxId;
    private int _intentPeak;
    private int _injectPeak;
    private int _ringDroppedBase;

    // GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8): control_link.c's intent_probe_t.
    private struct IntentProbe
    {
        public int ChangesSent;
        public int Link;
        public int Suspended;
        public int Transfer;
        public int Unanswered;
        public int Swallowed;
    }

    private IntentProbe _probe;

    private static void Probe(ref int counter) => counter = Math.Min(counter + 1, ushort.MaxValue);
    private bool _confirmDue;

    // enter_loader's bounded wait for the ack's delivery, made non-blocking: the C loop spins tud_task() until the queue
    // drains or the stall timeout passes, then reboots; here every poll and completion re-checks the same condition.
    private long? _loaderDeadlineMs;

    public ControlLink(
        PodState state,
        Link link,
        Tunables tunables,
        PodIdentityInfo identity,
        IPodClock clock,
        IPodChip chip,
        EventRing<IntentEvent> intents,
        EventRing<InjectEvent> injections,
        Mailbox<DiagState> diag,
        DiagControl diagControl,
        IPodTrace trace,
        BulkTransfer bulk)
    {
        _bulk = bulk;
        bulk.Control = this;
        _state = state;
        _link = link;
        _tunables = tunables;
        _identity = identity;
        _clock = clock;
        _chip = chip;
        _intents = intents;
        _injections = injections;
        _diag = diag;
        _diagControl = diagControl;
        _trace = trace;
    }

    private bool Recording => _identity.DevTools && _diagControl.Recording;

    /// <summary>Set once a trial image has been told it works (<c>pod_image_confirm_if_trial</c>); A/B slots are not emulated.</summary>
    public int ConfirmCalls { get; private set; }

    // ---------------------------------------------------------------- inbound

    /// <summary><c>on_control_transfer</c>: one transfer, parsed as a sequence of whole frames; junk drops the rest.</summary>
    public void OnControlTransfer(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        while (offset + ProtocolInfo.HeaderSize <= data.Length)
        {
            var id = (ControlMessageId)data[offset];
            if (!TryS2PPayloadSize(id, out var payloadSize))
            {
                _trace.Write(TraceSource.Core0, "rx-junk", $"unknown id 0x{(byte)id:X2}, rest of transfer dropped");
                break;
            }

            var frameSize = ProtocolInfo.HeaderSize + payloadSize;
            if (offset + frameSize > data.Length)
            {
                _trace.Write(TraceSource.Core0, "rx-junk", $"truncated {id}, rest of transfer dropped");
                break;
            }

            HandleFrame(data.Slice(offset, frameSize));
            offset += frameSize;
        }
    }

    private static bool TryS2PPayloadSize(ControlMessageId id, out int size)
    {
        size = id switch
        {
            ControlMessageId.HandshakeRequest => HandshakeRequest.PayloadSize,
            ControlMessageId.StateSync => StateSync.PayloadSize,
            ControlMessageId.SetVolume => SetVolume.PayloadSize,
            ControlMessageId.SetMute => SetMute.PayloadSize,
            ControlMessageId.HandshakeRejected => HandshakeRejected.PayloadSize,
            ControlMessageId.AudioName => AudioName.PayloadSize,
            ControlMessageId.ServiceStopping => ServiceStopping.PayloadSize,
            ControlMessageId.PodName => PodName.PayloadSize,
            ControlMessageId.EnterLoader => Contracts.Protocol.EnterLoader.PayloadSize,
            _ => -1,
        };
        return size >= 0;
    }

    private void HandleFrame(ReadOnlySpan<byte> frame)
    {
        var id = (ControlMessageId)frame[0];
        if (Recording)
        {
            _rxCount++;
            _lastRxMs = _clock.NowMs;
            _lastRxId = id;
        }

        if (_state.LinkState == PodLinkState.Updating)
        {
            _trace.Write(TraceSource.Core0, "rx-ignored", $"{id} while updating");
            return;
        }

        switch (id)
        {
            case ControlMessageId.EnterLoader:
                if (_bracketOpen)
                {
                    Send(new ChangeEnd());
                    _bracketOpen = false;
                }

                _swallowUntilChangeStart = true;
                ResyncDisarm();
                _state.SetLink(PodLinkState.Updating);
                break;

            case ControlMessageId.HandshakeRequest:
                _link.FlushTx();
                _link.BeginSessionDropCount();
                _bracketOpen = false;
                _swallowUntilChangeStart = true;
                ResyncDisarm();
                _bulk.Abort();
                Send(new Handshake
                {
                    ProtocolVersion = _identity.ProtocolVersion,
                    FirmwareVersion = _identity.FirmwareVersion,
                    BuildType = _identity.BuildType,
                });
                _state.SetLink(PodLinkState.Active);
                break;

            case ControlMessageId.StateSync:
            {
                ControlFrame.TryDecode<StateSync>(frame, out var sync);
                ResyncDisarm();
                _confirmDue = true;
                if (!_bracketOpen)
                {
                    _state.ApplySync(sync.Volume, sync.Muted != 0, sync.Flags);
                    break;
                }

                // Mid-gesture: the Pod filters the echo itself (docs/pod/02-usb-transport.md §2.7), dropping only the field the
                // gesture edits; the other one lands with the flags.
                switch (_bracketKind)
                {
                    case BracketKind.Volume:
                        _state.ApplySyncMutedOnly(sync.Muted != 0, sync.Flags);
                        break;
                    case BracketKind.Mute:
                        _state.ApplySyncVolumeOnly(sync.Volume, sync.Flags);
                        break;
                    default:
                        _state.ApplySyncFlagsOnly(sync.Flags);
                        break;
                }

                if (!_state.IsControllable)
                {
                    Send(new ChangeEnd());
                    _bracketOpen = false;
                    _swallowUntilChangeStart = true;
                    ResyncDisarm();
                }

                break;
            }

            case ControlMessageId.SetVolume when _identity.DevTools:
                ControlFrame.TryDecode<SetVolume>(frame, out var setVolume);
                PushInjection(InjectKind.Volume, setVolume.Volume);
                break;

            case ControlMessageId.SetMute when _identity.DevTools:
                ControlFrame.TryDecode<SetMute>(frame, out var setMute);
                PushInjection(InjectKind.Mute, setMute.Muted);
                break;

            case ControlMessageId.HandshakeRejected:
                ControlFrame.TryDecode<HandshakeRejected>(frame, out var rejected);
                _state.SetRejected(rejected.ExpectedProtocolVersion, _identity.ProtocolVersion);
                break;

            case ControlMessageId.AudioName:
                ControlFrame.TryDecode<AudioName>(frame, out var audioName);
                _state.ApplyAudioName(audioName.Flow, in audioName.Alias);
                break;

            case ControlMessageId.ServiceStopping:
                _state.SetLink(PodLinkState.WaitingHandshake);
                break;

            case ControlMessageId.PodName:
                ControlFrame.TryDecode<PodName>(frame, out var podName);
                _state.ApplyPodName(in podName.Name);
                break;

            default:
                _trace.Write(TraceSource.Core0, "rx-ignored", $"{id} (not handled by a {_identity.BuildType} build)");
                break;
        }
    }

    private void PushInjection(InjectKind kind, ushort value)
    {
        if (!_state.IsControllable)
        {
            _trace.Write(TraceSource.Core0, "inject-dropped", $"{kind} {value}: not controllable");
            return;
        }

        if (!_injections.TryPush(new InjectEvent(kind, value)))
        {
            _trace.Write(TraceSource.Core0, "ring-full", $"inject ring refused {kind} {value}");
            return;
        }

        NotePeak(ref _injectPeak, _injections.Used);
    }

    /// <summary><c>note_peak</c>: both rings' high-water marks are taken on Core 0, so Core 1's push carries no telemetry.</summary>
    private void NotePeak(ref int peak, int used)
    {
        if (Recording && used > peak)
        {
            peak = used;
        }
    }

    // ---------------------------------------------------------------- bus events (docs/pod/02-usb-transport.md §2.7)

    private void AbandonGesture()
    {
        if (_bracketOpen)
        {
            _bracketOpen = false;
            _swallowUntilChangeStart = true;
        }

        ResyncDisarm();
    }

    public void OnSuspend()
    {
        AbandonGesture();
        _state.SetBusSuspended(true);
    }

    public void OnResume()
    {
        _link.RestartStallClock();
        _state.SetBusSuspended(false);
    }

    public void OnMount()
    {
        _state.SetBusSuspended(false);
        if (_state.LinkState is not (PodLinkState.WaitingHandshake or PodLinkState.Updating))
        {
            AbandonGesture();
            _state.SetLink(PodLinkState.WaitingHandshake);
        }
    }

    public void OnUnmount()
    {
        AbandonGesture();
        if (_state.LinkState != PodLinkState.Updating)
        {
            _state.SetLink(PodLinkState.WaitingHandshake);
        }
    }

    // ---------------------------------------------------------------- poll

    /// <summary><c>control_link_poll</c>, run after every Core 0 wake.</summary>
    public void Poll()
    {
        CheckServiceAlive();
        CheckReconnectDue();
        _bulk.Poll();
        CheckResyncDue();
        CheckLoaderDelivery();

        if (_confirmDue)
        {
            _confirmDue = false;
            ConfirmCalls++;
        }

        NotePeak(ref _intentPeak, _intents.Used);
        // Backpressure (docs/pod/03-multicore.md §3.5): an intent is taken only while the TX queue has a slot for it, so a
        // burst waits in the ring instead of being dropped at the queue; a link that cannot deliver keeps draining.
        while ((_link.TxPending < Link.TxQueueDepth || _state.LinkState != PodLinkState.Active || _state.BusSuspended ||
                _state.TransferBusy) &&
               _intents.TryPop(out var intent))
        {
            HandleIntent(intent);
        }

        if (_identity.DevTools)
        {
            PublishDiag();
        }
    }

    private void HandleIntent(IntentEvent intent)
    {
        if (intent.Kind == IntentKind.LoaderReady)
        {
            if (_state.LinkState == PodLinkState.Updating)
            {
                EnterLoader();
            }

            return;
        }

        // The tap fallback (docs/pod/02-usb-transport.md §2.7), only with nothing in flight: a stuck frame is
        // CheckReconnectDue's job, and an unread request blocks further taps by itself.
        if (intent.Kind == IntentKind.ReconnectRequest)
        {
            if (_state.LinkState == PodLinkState.ServiceUnavailable && !_state.BusSuspended && _link.TxPending == 0)
            {
                Send(new ReconnectRequest());
            }
            else
            {
                _trace.Write(TraceSource.Core0, "intent-drained", $"{intent.Kind} (link {_state.LinkState}, {_link.TxPending} pending)");
            }

            return;
        }

        if (_state.LinkState != PodLinkState.Active || _state.BusSuspended)
        {
            // GESTURE PROBE: the firmware tests the link first, then the suspend.
            if (_state.LinkState != PodLinkState.Active) Probe(ref _probe.Link); else Probe(ref _probe.Suspended);
            _trace.Write(TraceSource.Core0, "intent-drained", $"{intent.Kind} (link {_state.LinkState}{(_state.BusSuspended ? ", suspended" : "")})");
            return;
        }

        if (_state.TransferBusy)
        {
            Probe(ref _probe.Transfer);
            _trace.Write(TraceSource.Core0, "intent-drained", $"{intent.Kind} (transfer)");
            return;
        }

        if (intent.Kind == IntentKind.ResyncRequest)
        {
            if (_state.SyncState == PodSyncState.Unanswered)
            {
                Send(new ResyncRequest());
            }

            return;
        }

        if (_state.SyncState == PodSyncState.Unanswered)
        {
            Probe(ref _probe.Unanswered);
            _trace.Write(TraceSource.Core0, "intent-drained", $"{intent.Kind} (unanswered)");
            return;
        }

        if (_swallowUntilChangeStart && intent.Kind != IntentKind.ChangeStart)
        {
            Probe(ref _probe.Swallowed);
            _trace.Write(TraceSource.Core0, "intent-swallowed", intent.Kind.ToString());
            return;
        }

        _swallowUntilChangeStart = false;

        switch (intent.Kind)
        {
            case IntentKind.ChangeStart:
                if (_resyncPhase == ResyncPhase.WaitResync)
                {
                    ResyncDisarm();
                }

                _bracketOpen = true;
                _bracketKind = (BracketKind)intent.Value;
                Send(new ChangeStart());
                Probe(ref _probe.ChangesSent);
                break;

            case IntentKind.VolumeDelta:
                Send(new VolumeChanged { Volume = intent.Value });
                break;

            case IntentKind.MuteDelta:
                Send(new MuteToggled { Muted = (byte)intent.Value });
                break;

            case IntentKind.ChangeEnd:
                _bracketOpen = false;
                ResyncArm(Send(new ChangeEnd()));
                _state.SetSyncState(PodSyncState.Pending);
                break;
        }
    }

    /// <summary><c>control_link_on_transfer_begin</c>: the gesture is closed on the Pod's side only.</summary>
    internal void OnTransferBegin()
    {
        _bracketOpen = false;
        _swallowUntilChangeStart = true;
        ResyncDisarm();
    }

    /// <summary><c>control_link_on_transfer_end</c>: a delivered reply waits the grace; a failure asks at once.</summary>
    internal void OnTransferEnd(bool replied)
    {
        if (replied)
        {
            _resyncPhase = ResyncPhase.WaitResync;
            _resyncAwaitDelivery = false;
            _resyncDeadlineMs = _clock.NowMs + _tunables.ResyncGraceMs;
            return;
        }

        if (Send(new ResyncRequest()))
        {
            _resyncPhase = ResyncPhase.WaitAnswer;
            _resyncAwaitDelivery = true;
            return;
        }

        _resyncPhase = ResyncPhase.WaitResync;
        _resyncAwaitDelivery = false;
        _resyncDeadlineMs = _clock.NowMs;
    }

    private void CheckServiceAlive()
    {
        if (_state.LinkState != PodLinkState.Active || _state.BusSuspended)
        {
            return;
        }

        if (_link.TxStallMs < _tunables.ServiceStallTimeoutMs)
        {
            return;
        }

        _trace.Write(TraceSource.Core0, "service-gone", $"a frame has been in flight {_link.TxStallMs} ms");
        _link.FlushTx();
        _state.SetLink(PodLinkState.ServiceUnavailable);
        _reconnectWatch = true;
    }

    /// <summary>
    /// <c>check_reconnect_due</c>: the frame the stall verdict gave up on completed after all, so a host is reading
    /// again — ask once for a fresh session (docs/pod/02-usb-transport.md §2.7).
    /// </summary>
    private void CheckReconnectDue()
    {
        if (!_reconnectWatch || _state.LinkState != PodLinkState.ServiceUnavailable || _state.BusSuspended || _link.TxPending > 0)
        {
            return;
        }

        _reconnectWatch = false;
        _trace.Write(TraceSource.Core0, "reconnect-request", "the stalled frame was read");
        Send(new ReconnectRequest());
    }

    /// <summary>Set when a stall verdict leaves a frame in flight; see <see cref="CheckReconnectDue"/>.</summary>
    private bool _reconnectWatch;

    private void ResyncDisarm()
    {
        _resyncPhase = ResyncPhase.Idle;
        _resyncAwaitDelivery = false;
    }

    private void ResyncArm(bool changeEndDelivered)
    {
        if (_resyncPhase == ResyncPhase.WaitAnswer)
        {
            return;
        }

        _resyncPhase = ResyncPhase.WaitResync;
        if (changeEndDelivered)
        {
            _resyncAwaitDelivery = true;
            return;
        }

        _resyncAwaitDelivery = false;
        _resyncDeadlineMs = _clock.NowMs + _tunables.ResyncTimeoutMs;
    }

    private void CheckResyncDue()
    {
        if (_resyncPhase == ResyncPhase.Idle || _state.LinkState != PodLinkState.Active || _state.BusSuspended)
        {
            return;
        }

        if (_resyncAwaitDelivery)
        {
            if (_link.TxPending > 0)
            {
                return;
            }

            _resyncAwaitDelivery = false;
            _resyncDeadlineMs = _clock.NowMs + _tunables.ResyncGraceMs;
        }

        if (_clock.NowMs < _resyncDeadlineMs)
        {
            return;
        }

        if (_resyncPhase == ResyncPhase.WaitAnswer)
        {
            ResyncDisarm();
            EnterUnanswered();
            return;
        }

        if (!Send(new ResyncRequest()))
        {
            return;
        }

        _resyncPhase = ResyncPhase.WaitAnswer;
        _resyncAwaitDelivery = true;
    }

    private void EnterUnanswered()
    {
        if (_bracketOpen)
        {
            Send(new ChangeEnd());
            _bracketOpen = false;
            _swallowUntilChangeStart = true;
        }

        _state.SetSyncState(PodSyncState.Unanswered);
        Send(new ResyncRequest());
    }

    private void EnterLoader()
    {
        if (Send(new EnterLoaderAck()))
        {
            _loaderDeadlineMs = _clock.NowMs + _tunables.ServiceStallTimeoutMs;
            CheckLoaderDelivery();
            return;
        }

        RebootToLoader();
    }

    private void CheckLoaderDelivery()
    {
        if (_loaderDeadlineMs is not { } deadline || (_link.TxPending > 0 && _clock.NowMs < deadline))
        {
            return;
        }

        RebootToLoader();
    }

    private void RebootToLoader()
    {
        _loaderDeadlineMs = null;
        _trace.Write(TraceSource.Core0, "reboot", "rom_reset_usb_boot: into the loader");
        _chip.RebootToLoader();
    }

    /// <summary>A Core 0 wake from a completed IN transfer: the loader wait may be over.</summary>
    public void OnTxDelivered() => CheckLoaderDelivery();

    private bool Send<T>(T message)
        where T : unmanaged, IControlMessage
    {
        var sent = _link.Send(ControlFrame.Encode(in message));
        if (!sent)
        {
            _trace.Write(TraceSource.Core0, "tx-dropped", $"{T.Id} ({(_link.TxPending >= Link.TxQueueDepth ? "queue full" : "link not ready")})");
        }

        return sent;
    }

    private void PublishDiag()
    {
        // Reset clears everything Core 0 records; published even while stopped. The temperature and USB-bus recorders
        // are not emulated (docs/service/09-debug-bridge.md §9.2).
        var reset = _diagControl.TakeResetRequest();
        if (reset)
        {
            _rxCount = 0;
            _intentPeak = 0;
            _injectPeak = 0;
            _ringDroppedBase = _intents.PushDropped + _injections.PushDropped;
            _probe = default;
            _link.ResetDropCounts();
        }

        if (!_diagControl.Recording && !reset)
        {
            return;
        }

        var diag = new DiagState
        {
            RxCount = _rxCount,
            LastRxMs = _lastRxMs,
            TxDropped = _link.TxDropped,
            TxDroppedSession = _link.TxDroppedSession,
            TxStallMs = _link.TxStallMs,
            IntentUsed = _intents.Used,
            InjectUsed = _injections.Used,
            RingCapacity = _intents.Capacity,
            IntentPeak = _intentPeak,
            InjectPeak = _injectPeak,
            RingDropped = Math.Min(_intents.PushDropped + _injections.PushDropped - _ringDroppedBase, ushort.MaxValue),
            ChangesSent = _probe.ChangesSent,
            DiscardedLink = _probe.Link,
            DiscardedSuspended = _probe.Suspended,
            DiscardedTransfer = _probe.Transfer,
            DiscardedUnanswered = _probe.Unanswered,
            DiscardedSwallowed = _probe.Swallowed,
            LastRxId = _lastRxId,
            TxPending = _link.TxPending,
            BracketOpen = _bracketOpen,
            ResyncPhase = _resyncPhase,
        };

        if (diag != _diag.Read())
        {
            _diag.Publish(diag);
        }
    }
}
