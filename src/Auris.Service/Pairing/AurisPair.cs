using System.Threading.Channels;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Audio;
using Auris.Service.Commands;
using Auris.Service.Diagnostics;
using Auris.Service.Orchestration;
using Auris.Service.Pods;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Pairing;

public enum PairCommandKind
{
    SetVolume,
    SetMute,
    ToggleMute,
    ForceResync,
    Query,
}

public sealed record PairCommand(PairCommandKind Kind, float Volume = 0, bool Muted = false);

/// <summary>What the Pod is told it is driving (docs/service/16-pod-protocol.md §16.4): the endpoint's saved name, falling back to its Windows name.</summary>
public readonly record struct AudioIdentity(string Alias, AudioFlow Flow);

/// <summary>
/// Wiring between one PodLink and one AudioLink (docs/service/03-macro-architecture.md §3.6). Owns the direct hot-path
/// actuation channel, the composite StateSync derivation (docs/service/06-entity-lifecycle.md §6.5), AudioName (docs/service/16-pod-protocol.md §16.4) and echo suppression during
/// Pod-driven changes (docs/service/03-macro-architecture.md §3.6).
/// All state below is owned by the single mailbox loop; public methods only enqueue.
/// </summary>
public sealed class AurisPair : IPodInputSink, IAudioStateObserver, IAsyncDisposable
{
    private readonly Channel<Message> _mailbox = Channel.CreateUnbounded<Message>(new UnboundedChannelOptions { SingleReader = true });
    private readonly IOrchestratorInbox _inbox;
    private readonly TimeProvider _timeProvider;
    private readonly Func<TimeSpan> _changeTimeout;
    private readonly ILogger _logger;
    private readonly PairTracer _tracer;
    private readonly ITimer _changeTimer;
    private readonly Task _loop;

    // Tags every write this pair makes for its Pod, for the pair's whole life; Core Audio hands it back on the notification
    // the write causes, so the pair recognises its own echoes exactly (docs/service/03-macro-architecture.md §3.6). Pipe
    // commands are written with a tag of their own, so their changes count as foreign.
    private readonly Guid _podWriteContext = Guid.NewGuid();

    // --- loop-owned state ---
    private bool _podLive;
    private bool _audioPresent;
    private bool _operational;
    private bool _suppressing;
    private BracketField _bracketField;
    private long _lastChangePacket;
    private StateSync? _lastSent;
    private AudioState _lastAudio;
    private AudioIdentity? _identity;
    private bool _swallowingStaleInput;

    private int _pending;

    /// <summary>
    /// <paramref name="changeTimeout"/> is read live rather than captured once, so a runtime change to the
    /// <c>change-timeout-ms</c> setting (docs/service/03-macro-architecture.md §3.8.1) applies to the next re-armed bracket without recreating the pair.
    /// <paramref name="swallowStaleInput"/> is set when this pair replaces a previous association of the same Pod (docs/service/03-macro-architecture.md §3.15):
    /// input already in flight for the old endpoint must not actuate on the new one.
    /// </summary>
    public AurisPair(PodLink pod, AudioLink audio, IOrchestratorInbox inbox, TimeProvider timeProvider, Func<TimeSpan> changeTimeout, ILogger logger,
        PairTracer tracer, bool swallowStaleInput = false)
    {
        _swallowingStaleInput = swallowStaleInput;
        _tracer = tracer;
        Pod = pod;
        Audio = audio;
        _inbox = inbox;
        _timeProvider = timeProvider;
        _changeTimeout = changeTimeout;
        _logger = logger;
        _changeTimer = timeProvider.CreateTimer(
            static state => ((AurisPair)state!).Post(new Message(MessageKind.ChangeTimeout)),
            this,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
        _loop = Task.Run(RunAsync);
    }

    public string Serial => Pod.Serial;

    public Guid AudioId => Audio.AudioId;

    public PodLink Pod { get; }

    public AudioLink Audio { get; }

    /// <summary>
    /// Orchestrator → pair: current liveness of both sides and the paired audio's identity, always sent together as one
    /// immutable snapshot (the registry that owns them is not readable from this loop, docs/service/04-concurrency.md §4.1).
    /// </summary>
    /// <param name="endpointId">The raw endpoint the audio entity currently resolves to (docs/service/17-audio-endpoint-identity.md §17.1); null while absent.</param>
    public void UpdateAvailability(bool podLive, string? endpointId, AudioIdentity identity) =>
        Post(new Message(MessageKind.Availability, PodLive: podLive, EndpointId: endpointId, Identity: identity));

    /// <summary>
    /// Orchestrator → pair: how much of this pair's work to stream (docs/service/20-trace-stream.md §20.4). Delivered as a mailbox message like any
    /// other input, so the level ends up as a plain field on this loop — no lock, no volatile, and no lookup at emit
    /// time. Off is the default, and while it is Off the pair builds nothing at all.
    /// </summary>
    public void SetTraceLevel(TraceLevel level) => Post(new Message(MessageKind.TraceLevel, TraceLevel: level));

    /// <summary>
    /// A pipe command that affects this pair without being addressed to it — a rename, an unpair, a dropped Pod, a
    /// reload (docs/service/20-trace-stream.md §20.1). Traced as the cause of whatever the pair does next, so a watcher never sees an effect with no
    /// visible cause. Deliberately carries no session: which client sent it is not disclosed (docs/service/05-command-surface.md §5, events carry no
    /// originator). Posted rather than emitted here because the tracer belongs to the loop; queued ahead of the effect
    /// it explains, and drained by <see cref="DisposeAsync"/> before a pair being torn down goes away.
    /// </summary>
    [System.Diagnostics.Conditional("AURIS_DEV_TOOLS")]
    public void NoteCommand(string verb, string? detail = null) =>
        Post(new Message(MessageKind.CommandNote, Note: verb, NoteDetail: detail));

    /// <summary>Command Router → pair: reply is completed from the pair's loop (the hub never awaits it).</summary>
    public void Submit(PairCommand command, TaskCompletionSource<CommandResult> reply)
    {
        if (!Post(new Message(MessageKind.Command, Command: command, Reply: reply)))
        {
            reply.TrySetResult(CommandResult.Error(CommandStatus.Conflict, $"Pair {Serial} is being torn down."));
        }
    }

    void IPodInputSink.OnPodInput(PodInput input) => Post(new Message(MessageKind.PodInput, Input: input));

    // Only the tag is taken from the notification; its values are not, see HandleAudioChanged.
    void IAudioStateObserver.OnAudioStateChanged(AudioChange change) => Post(new Message(MessageKind.AudioChanged, EventContext: change.EventContext));

    public async ValueTask DisposeAsync()
    {
        _mailbox.Writer.TryComplete();
        await _loop;
        await _changeTimer.DisposeAsync();
    }

    private bool Post(in Message message)
    {
        // Counted before the write so the reader's decrement can never run first.
        Interlocked.Increment(ref _pending);
        if (_mailbox.Writer.TryWrite(message))
        {
            return true;
        }

        Interlocked.Decrement(ref _pending);
        return false;
    }

    /// <summary>
    /// Messages queued and not yet taken. For tests that need a backlog to exist before they release it; kept by hand
    /// because a single-reader channel cannot count.
    /// </summary>
    internal int PendingMessages => Volatile.Read(ref _pending);

    private async Task RunAsync()
    {
        await foreach (var taken in _mailbox.Reader.ReadAllAsync())
        {
            Interlocked.Decrement(ref _pending);
            var message = taken;
            try
            {
                CoalesceVolume(ref message);
                Handle(in message);
            }
            catch (AudioEndpointUnavailableException ex)
            {
                // AudioLink has already deactivated and asked discovery to confirm the departure.
                SuspendAfterAudioFault(ex.EndpointId);
                message.Reply?.TrySetResult(CommandResult.Error(CommandStatus.Conflict, $"Audio {AudioId} became unavailable."));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Pair {Serial}<->{AudioId} failed handling {Kind}", Serial, AudioId, message.Kind);
                message.Reply?.TrySetResult(CommandResult.Error(CommandStatus.Failed, ex.Message));
            }
        }

        _changeTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Audio.Deactivate();
    }

    /// <summary>
    /// docs/service/03-macro-architecture.md §3.6, docs/service/04-concurrency.md §4: when a Pod volume value is taken while newer ones already wait right behind it, only the newest is
    /// actuated. A backlog forms only when the endpoint is slower than the Pod — a Core Audio call stalling mid-drag, or
    /// a Pod sending faster than any real gesture — and replaying it would keep moving the card long after the finger
    /// stopped. Skipped values are stale by then, so this is not throttling: with no backlog, every value is written.
    /// Only consecutive volume values merge; anything else (a bracket boundary, a mute, a command) ends the run and keeps
    /// its place, so ordering and brackets are untouched.
    /// </summary>
    private void CoalesceVolume(ref Message message)
    {
        while (message is { Kind: MessageKind.PodInput, Input.Kind: PodInputKind.VolumeChanged }
            && _mailbox.Reader.TryPeek(out var next)
            && next is { Kind: MessageKind.PodInput, Input.Kind: PodInputKind.VolumeChanged }
            && _mailbox.Reader.TryRead(out next))
        {
            Interlocked.Decrement(ref _pending);
            // Still a frame the Pod sent: traced as one that was never written, and counted in its bracket's summary.
            _tracer.BracketSample("volume-changed", message.Input.Volume, null, "superseded by a newer value already queued");
            message = next;
        }
    }

    private void Handle(in Message message)
    {
        switch (message.Kind)
        {
            case MessageKind.Availability:
                ApplyAvailability(message.PodLive, message.EndpointId, message.Identity!.Value);
                break;
            case MessageKind.PodInput:
                HandlePodInput(message.Input);
                break;
            case MessageKind.AudioChanged:
                HandleAudioChanged(message.EventContext);
                break;
            case MessageKind.ChangeTimeout:
                if (_suppressing && _timeProvider.GetElapsedTime(_lastChangePacket) >= _changeTimeout())
                {
                    _logger.LogDebug("Pair {Serial}: change timed out without ChangeEnd", Serial);
                    EndSuppression(BracketOutcome.TimedOut);
                }

                break;
            case MessageKind.Command:
                HandleCommand(message.Command!, message.Reply!);
                break;
            case MessageKind.TraceLevel:
                _tracer.Level = message.TraceLevel;
                break;
            case MessageKind.CommandNote:
                _tracer.Atomic(TraceOrigin.Command, message.Note!, message.NoteDetail);
                break;
        }
    }

    private void ApplyAvailability(bool podLive, string? endpointId, AudioIdentity identity)
    {
        var audioPresent = endpointId is not null;
        if (!podLive)
        {
            _lastSent = null; // a reconnecting Pod always gets a fresh authoritative sync
        }

        // docs/service/16-pod-protocol.md §16.4 AudioName triggers, from the Pod's point of view: Paired sets (a new pair, or the Pod's session becoming
        // live while paired), AudioAvailable sets while paired, or the paired endpoint's identity changes while paired.
        var pairedRising = podLive && !_podLive;
        var audioRising = podLive && _podLive && audioPresent && !_audioPresent;
        var identityChanged = podLive && _podLive && _identity != identity;
        _identity = identity;

        _podLive = podLive;
        _audioPresent = audioPresent;
        var shouldOperate = podLive && audioPresent;

        if (shouldOperate && _operational && !string.Equals(Audio.EndpointId, endpointId, StringComparison.OrdinalIgnoreCase))
        {
            // The audio entity now resolves to a different physical endpoint: start over on the new one.
            _operational = false;
            DiscardSuppression("the endpoint changed under the gesture");
            Audio.Deactivate();
        }

        if (shouldOperate && !_operational)
        {
            TryOperate(endpointId!);
        }
        else if (!shouldOperate && _operational)
        {
            _operational = false;
            DiscardSuppression(podLive ? "the endpoint went away mid-gesture" : "the Pod went away mid-gesture");
            Audio.Deactivate();
            _tracer.Atomic(TraceOrigin.Pair, "suspended", $"pod live: {(podLive ? "yes" : "no")}, audio present: {(audioPresent ? "yes" : "no")}");
            _logger.LogInformation("Pair {Serial}<->{AudioId} suspended (pod live: {PodLive}, audio present: {AudioPresent})",
                Serial, AudioId, podLive, audioPresent);
        }

        if (_podLive)
        {
            // Identity before state, so the Pod already knows what it is driving when the controls appear.
            if (pairedRising || audioRising || identityChanged)
            {
                SendAudioName(identity);
            }

            SendStateSync(force: true);
        }

        Report();
    }

    private void TryOperate(string endpointId)
    {
        try
        {
            if (!Audio.TryActivate(endpointId, this))
            {
                _audioPresent = false; // a later successful activation then counts as the audio becoming available
                return;
            }

            _lastAudio = Audio.ReadState();
            _operational = true;
            _tracer.Atomic(TraceOrigin.Pair, "operational", $"endpoint {endpointId}", _lastAudio.Volume, _lastAudio.Muted);
            _logger.LogInformation("Pair {Serial}<->{AudioId} operational on endpoint {EndpointId}", Serial, AudioId, endpointId);
        }
        catch (AudioEndpointUnavailableException)
        {
            _audioPresent = false;
        }
    }

    /// <summary>The endpoint failed mid-operation: behave at once as if it had departed; discovery confirms the rest.</summary>
    private void SuspendAfterAudioFault(string endpointId)
    {
        _logger.LogWarning("Pair {Serial}<->{AudioId} suspended: endpoint {EndpointId} became unavailable", Serial, AudioId, endpointId);
        _tracer.Atomic(TraceOrigin.Audio, "endpoint-fault", $"endpoint {endpointId} became unavailable");
        _operational = false;
        _audioPresent = false;
        DiscardSuppression("the endpoint faulted mid-gesture");
        Audio.Deactivate();
        if (_podLive)
        {
            SendStateSync(force: true);
        }

        Report();
    }

    private void SendAudioName(AudioIdentity identity)
    {
        // docs/service/22-first-real-pod-run.md §22.2 finding 1: the frame used to leave no trace, so docs/service/20-trace-stream.md §20 could not show which name the Pod was given.
        _tracer.Atomic(TraceOrigin.Pair, "audio-name", $"\"{identity.Alias}\" ({identity.Flow})");
        Pod.TrySend(new AudioName
        {
            Flow = identity.Flow == AudioFlow.Capture ? AudioNameFlow.Capture : AudioNameFlow.Render,
            Alias = AudioAlias.FromString(identity.Alias),
        });
    }

    private void HandlePodInput(PodInput input)
    {
        // docs/service/16-pod-protocol.md §16.6: answered unconditionally, so ahead of the operational gate below — the Pod only asks when its mirror is
        // stale, and a suspended pair's flags-only sync is exactly the honest answer. Never bracketed, so suppression
        // does not apply either: a request that raced a new gesture is filtered by the Pod, not withheld here.
        if (input.Kind == PodInputKind.ResyncRequest)
        {
            if (_operational)
            {
                _lastAudio = Audio.ReadState(); // answer from the settled value, as the end of a bracket does
            }

            _tracer.Atomic(TraceOrigin.Pod, "resync-request", _operational ? null : "answered from a suspended pair");
            SendStateSync(force: true);
            return;
        }

        // docs/service/03-macro-architecture.md §3.15: this pair replaced a previous association, and frames the Pod sent for the old endpoint can still be in
        // flight — a drag's remaining deltas, or the ChangeEnd closing a bracket this pair never saw opened. Actuating
        // those on the new endpoint would apply the user's intent for one card to another. Swallow until the Pod shows a
        // bracket boundary: a ChangeStart (a genuinely new gesture, honoured from here on) or a ChangeEnd (the Pod's own
        // force-close of the old one, per docs/pod/02-usb-transport.md §2.7, which is residue and dropped with the rest).
        if (_swallowingStaleInput)
        {
            if (input.Kind is not (PodInputKind.ChangeStart or PodInputKind.ChangeEnd))
            {
                _logger.LogDebug("Pair {Serial}<->{AudioId}: swallowed {Kind} left over from the previous pairing", Serial, AudioId, input.Kind);
                _tracer.Atomic(TraceOrigin.Pod, "swallowed", $"{input.Kind} left over from the previous pairing (§3.15)");
                return;
            }

            _swallowingStaleInput = false;
            _tracer.Atomic(TraceOrigin.Pair, "stale-input-swallow-ended", $"ended by {input.Kind}");
            if (input.Kind == PodInputKind.ChangeEnd)
            {
                Report(); // the swallow ended, which docs/service/21-pipe-surface-audit.md §21 makes visible; nothing is open on this side to close
                return;
            }
        }

        if (!_operational)
        {
            _tracer.Atomic(TraceOrigin.Pod, "dropped", $"{input.Kind} while not operational");
            return;
        }

        switch (input.Kind)
        {
            case PodInputKind.ChangeStart:
                _suppressing = true;
                _bracketField = BracketField.Unknown; // learnt from the bracket's first value
                MarkChangePacket();
                _tracer.BracketOpen(_lastAudio.Volume, _lastAudio.Muted);
                Report(); // a bracket opening changes IsChangeInProgress, which clients now see without asking (docs/service/21-pipe-surface-audit.md §21)
                break;

            case PodInputKind.ChangeEnd:
                if (_suppressing)
                {
                    EndSuppression(BracketOutcome.Completed);
                }
                else
                {
                    _tracer.Frame(TraceOrigin.Pod, "change-end", "no bracket was open"); // stray: harmless no-op (docs/service/03-macro-architecture.md §3.6)
                }

                break;

            case PodInputKind.VolumeChanged:
                if (_suppressing)
                {
                    MarkChangePacket();
                    _bracketField |= BracketField.Volume;
                }

                _tracer.BracketSample("volume-changed", input.Volume, null);
                Audio.SetVolume(input.Volume, _podWriteContext); // actuation is never throttled, only the echo is
                break;

            case PodInputKind.MuteToggled:
                if (_suppressing)
                {
                    MarkChangePacket();
                    _bracketField |= BracketField.Mute;
                }

                _tracer.BracketSample("mute-toggled", null, input.Muted);
                Audio.SetMute(input.Muted, _podWriteContext);
                break;
        }
    }

    private void HandleAudioChanged(Guid eventContext)
    {
        if (!_operational)
        {
            return; // stale notification from a subscription already torn down
        }

        // The notification only says "something changed" and who wrote it. Core Audio delivers it asynchronously, so its
        // values can be intermediate ones from earlier in a drag; the settled value read now is what the Pod must converge to
        // (docs/service/03-macro-architecture.md §3.6).
        _lastAudio = Audio.ReadState();
        var held = HoldReason(eventContext);
        _tracer.Frame(TraceOrigin.Audio, "audio-changed", held, _lastAudio.Volume, _lastAudio.Muted);
        if (held is not null)
        {
            return;
        }

        SendStateSync(force: false);
        Report();
    }

    /// <summary>
    /// docs/service/03-macro-architecture.md §3.6: why a change is not forwarded to the Pod, or null to forward it. Outside a
    /// bracket everything is: the sync is built from the settled read, so this Pod's late echo of a closed bracket matches the
    /// resync already sent and is skipped as a duplicate, while an unbracketed write still gets its confirmation. Inside one,
    /// this Pod's own echo never is. A foreign change is, unless it only moves the field the open bracket is editing: forwarding
    /// that would only be dropped by the Pod, which filters the same field itself (docs/pod/02-usb-transport.md §2.7). Until
    /// the bracket's first value says which field that is, everything foreign is forwarded and the Pod, which knows, decides.
    /// "Moves" is measured against what the Pod was last sent, not the last notification, so a foreign change already folded
    /// into an earlier read is still forwarded.
    /// </summary>
    private string? HoldReason(Guid eventContext)
    {
        if (!_suppressing)
        {
            return null;
        }

        if (eventContext == _podWriteContext)
        {
            return "held: this Pod's own write";
        }

        if (_bracketField == BracketField.Unknown || _lastSent is not { } sent)
        {
            return null;
        }

        var volumeMoved = sent.Volume != VolumeScale.ToWire(_lastAudio.Volume);
        var muteMoved = (sent.Muted != 0) != _lastAudio.Muted;
        return _bracketField switch
        {
            BracketField.Volume when !muteMoved => "held: only the volume the bracket is editing",
            BracketField.Mute when !volumeMoved => "held: only the mute the bracket is editing",
            BracketField.Both => "held: the bracket edits both",
            _ => null,
        };
    }

    private void HandleCommand(PairCommand command, TaskCompletionSource<CommandResult> reply)
    {
        if (command.Kind == PairCommandKind.Query)
        {
            reply.TrySetResult(CommandResult.Ok(Snapshot()));
            return;
        }

        if (command.Kind == PairCommandKind.ForceResync)
        {
            _tracer.Atomic(TraceOrigin.Command, "force-resync");
            var sent = _podLive && SendStateSync(force: true);
            reply.TrySetResult(sent
                ? CommandResult.Ok(Snapshot(), "StateSync sent.")
                : CommandResult.Error(CommandStatus.Conflict, $"Pod {Serial} is not connected."));
            return;
        }

        var verb = command.Kind switch
        {
            PairCommandKind.SetVolume => "set-volume",
            PairCommandKind.SetMute => "set-mute",
            _ => "toggle-mute",
        };

        if (!_operational)
        {
            // docs/service/20-trace-stream.md §20.2: level 1 is never silent when something happened — a refused command is an occurrence too.
            _tracer.Atomic(TraceOrigin.Command, verb, "refused: pair not operational");
            reply.TrySetResult(CommandResult.Error(CommandStatus.Conflict,
                $"Pair {Serial}<->{AudioId} is not operational (pod live: {(_podLive ? "yes" : "no")}, audio present: {(_audioPresent ? "yes" : "no")})."));
            return;
        }

        _tracer.Atomic(TraceOrigin.Command, verb, volume: command.Kind == PairCommandKind.SetVolume ? command.Volume : null,
           muted: command.Kind == PairCommandKind.SetMute ? command.Muted : null);

        // Actuated immediately like any other write. Tagged as not this Pod's, so its confirmation reaches the Pod as a
        // foreign change would, by the same rules mid-bracket (docs/service/03-macro-architecture.md §3.6).
        var commandContext = Guid.NewGuid();
        switch (command.Kind)
        {
            case PairCommandKind.SetVolume:
                Audio.SetVolume(command.Volume, commandContext);
                break;
            case PairCommandKind.SetMute:
                Audio.SetMute(command.Muted, commandContext);
                break;
            case PairCommandKind.ToggleMute:
                Audio.SetMute(!Audio.ReadState().Muted, commandContext);
                break;
        }

        _lastAudio = Audio.ReadState();
        reply.TrySetResult(CommandResult.Ok(Snapshot()));
    }

    private void MarkChangePacket()
    {
        _lastChangePacket = _timeProvider.GetTimestamp();
        _changeTimer.Change(_changeTimeout(), Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// <paramref name="outcome"/> is what docs/service/20-trace-stream.md §20.2 refuses to collapse: a bracket the Pod closed with a ChangeEnd and one
    /// the sliding timeout closed for it mean very different things, and the second is the more interesting.
    /// </summary>
    private void EndSuppression(BracketOutcome outcome)
    {
        CancelSuppression();
        _lastAudio = Audio.ReadState();
        _tracer.BracketClose(outcome, _lastAudio.Volume, _lastAudio.Muted);
        SendStateSync(force: true); // exactly one authoritative resync, from the real settled value
        Report();
    }

    /// <summary>
    /// A bracket that ends because the pair lost a side, not because the Pod or the timeout closed it (docs/service/20-trace-stream.md §20.2). Nothing
    /// is resynced — there is nothing operational to resync from — but the trace still says the gesture died, and
    /// releases its id.
    /// </summary>
    private void DiscardSuppression(string reason)
    {
        if (_suppressing)
        {
            _tracer.BracketDiscard(reason, _lastAudio.Volume, _lastAudio.Muted);
        }

        CancelSuppression();
    }

    private void CancelSuppression()
    {
        _suppressing = false;
        _changeTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Non-forced syncs identical to the last one sent are skipped (e.g. a late echo right after a resync).</summary>
    private bool SendStateSync(bool force)
    {
        var sync = _operational
            ? new StateSync
            {
                Volume = VolumeScale.ToWire(_lastAudio.Volume),
                Muted = _lastAudio.Muted ? (byte)1 : (byte)0,
                Flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable,
            }
            : new StateSync { Flags = StateSyncFlags.Paired };

        if (!force && _lastSent is { } last
            && last.Volume == sync.Volume && last.Muted == sync.Muted && last.Flags == sync.Flags)
        {
            // docs/service/20-trace-stream.md §20.2 level 2: a sync skipped as a duplicate and one that was never generated are indistinguishable
            // from outside, and telling them apart is most of the value of watching this at all.
            _tracer.Frame(TraceOrigin.Pair, "state-sync-skipped", "identical to the last one sent");
            return false;
        }

        if (!Pod.TrySend(in sync))
        {
            _tracer.Frame(TraceOrigin.Pair, "state-sync-not-sent", "the Pod link would not accept it");
            return false;
        }

        _tracer.Frame(TraceOrigin.Pair, force ? "state-sync-forced" : "state-sync",
            volume: _operational ? _lastAudio.Volume : null, muted: _operational ? _lastAudio.Muted : null);
        _lastSent = sync;
        return true;
    }

    private void Report() =>
        _inbox.Post(new PairStateReported(Serial, _operational ? _lastAudio : null, Snapshot()));

    private PairStateInfo Snapshot() =>
        new(
            Serial,
            AudioId.ToString(),
            _operational ? PairChannelState.Operational : PairChannelState.Suspended,
            _suppressing,
            _operational ? _lastAudio.Volume : null,
            _operational ? _lastAudio.Muted : null,
            _podLive,
            _audioPresent,
            _swallowingStaleInput);

    /// <summary>Which fields the open bracket's values have touched: Unknown until its first one.</summary>
    [Flags]
    private enum BracketField : byte
    {
        Unknown = 0,
        Volume = 1,
        Mute = 2,
        Both = Volume | Mute,
    }

    private enum MessageKind : byte
    {
        Availability,
        PodInput,
        AudioChanged,
        ChangeTimeout,
        Command,
        TraceLevel,
        CommandNote,
    }

    /// <summary>Value-type message: Pod input and audio echoes arrive at touch-sampling rate (docs/service/04-concurrency.md §4.1).</summary>
    private readonly record struct Message(
        MessageKind Kind,
        PodInput Input = default,
        bool PodLive = false,
        string? EndpointId = null,
        AudioIdentity? Identity = null,
        PairCommand? Command = null,
        TaskCompletionSource<CommandResult>? Reply = null,
        TraceLevel TraceLevel = TraceLevel.Off,
        string? Note = null,
        string? NoteDetail = null,
        Guid EventContext = default);
}
