using System.Threading.Channels;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Audio;
using Auris.Service.Commands;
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

/// <summary>What the Pod is told it is driving (§16.4): the endpoint's saved name, falling back to its Windows name.</summary>
public readonly record struct AudioIdentity(string Alias, AudioFlow Flow);

/// <summary>
/// Wiring between one PodLink and one AudioLink (src/Auris.Service/CLAUDE.md §3.6). Owns the direct hot-path
/// actuation channel, the composite StateSync derivation (§6.5), AudioName (§16.4) and echo suppression during
/// Pod-driven changes (§3.6).
/// All state below is owned by the single mailbox loop; public methods only enqueue.
/// </summary>
public sealed class AurisPair : IPodInputSink, IAudioStateObserver, IAsyncDisposable
{
    private readonly Channel<Message> _mailbox = Channel.CreateUnbounded<Message>(new UnboundedChannelOptions { SingleReader = true });
    private readonly IOrchestratorInbox _inbox;
    private readonly TimeProvider _timeProvider;
    private readonly Func<TimeSpan> _changeTimeout;
    private readonly ILogger _logger;
    private readonly ITimer _changeTimer;
    private readonly Task _loop;

    // --- loop-owned state ---
    private bool _podLive;
    private bool _audioPresent;
    private bool _operational;
    private bool _suppressing;
    private long _lastChangePacket;
    private StateSync? _lastSent;
    private AudioState _lastAudio;
    private AudioIdentity? _identity;
    private bool _swallowingStaleInput;

    /// <summary>
    /// <paramref name="changeTimeout"/> is read live rather than captured once, so a runtime change to the
    /// <c>change-timeout-ms</c> setting (§3.8.1) applies to the next re-armed bracket without recreating the pair.
    /// <paramref name="swallowStaleInput"/> is set when this pair replaces a previous association of the same Pod (§3.15):
    /// input already in flight for the old endpoint must not actuate on the new one.
    /// </summary>
    public AurisPair(PodLink pod, AudioLink audio, IOrchestratorInbox inbox, TimeProvider timeProvider, Func<TimeSpan> changeTimeout, ILogger logger,
        bool swallowStaleInput = false)
    {
        _swallowingStaleInput = swallowStaleInput;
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
    /// immutable snapshot (the registry that owns them is not readable from this loop, §4.1).
    /// </summary>
    /// <param name="endpointId">The raw endpoint the audio entity currently resolves to (§17.1); null while absent.</param>
    public void UpdateAvailability(bool podLive, string? endpointId, AudioIdentity identity) =>
        Post(new Message(MessageKind.Availability, PodLive: podLive, EndpointId: endpointId, Identity: identity));

    /// <summary>Command Router → pair: reply is completed from the pair's loop (the hub never awaits it).</summary>
    public void Submit(PairCommand command, TaskCompletionSource<CommandResult> reply)
    {
        if (!Post(new Message(MessageKind.Command, Command: command, Reply: reply)))
        {
            reply.TrySetResult(CommandResult.Error(CommandStatus.Conflict, $"Pair {Serial} is being torn down."));
        }
    }

    void IPodInputSink.OnPodInput(PodInput input) => Post(new Message(MessageKind.PodInput, Input: input));

    void IAudioStateObserver.OnAudioStateChanged(AudioChange change) => Post(new Message(MessageKind.AudioChanged)); // payload deliberately unused, see HandleAudioChanged

    public async ValueTask DisposeAsync()
    {
        _mailbox.Writer.TryComplete();
        await _loop;
        await _changeTimer.DisposeAsync();
    }

    private bool Post(in Message message) => _mailbox.Writer.TryWrite(message);

    private async Task RunAsync()
    {
        await foreach (var message in _mailbox.Reader.ReadAllAsync())
        {
            try
            {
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
                HandleAudioChanged();
                break;
            case MessageKind.ChangeTimeout:
                if (_suppressing && _timeProvider.GetElapsedTime(_lastChangePacket) >= _changeTimeout())
                {
                    _logger.LogDebug("Pair {Serial}: change timed out without ChangeEnd", Serial);
                    EndSuppression();
                }

                break;
            case MessageKind.Command:
                HandleCommand(message.Command!, message.Reply!);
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

        // §16.4 AudioName triggers, from the Pod's point of view: Paired sets (a new pair, or the Pod's session becoming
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
            CancelSuppression();
            Audio.Deactivate();
        }

        if (shouldOperate && !_operational)
        {
            TryOperate(endpointId!);
        }
        else if (!shouldOperate && _operational)
        {
            _operational = false;
            CancelSuppression();
            Audio.Deactivate();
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
        _operational = false;
        _audioPresent = false;
        CancelSuppression();
        Audio.Deactivate();
        if (_podLive)
        {
            SendStateSync(force: true);
        }

        Report();
    }

    private void SendAudioName(AudioIdentity identity) =>
        Pod.TrySend(new AudioName
        {
            Flow = identity.Flow == AudioFlow.Capture ? AudioNameFlow.Capture : AudioNameFlow.Render,
            Alias = AudioAlias.FromString(identity.Alias),
        });

    private void HandlePodInput(PodInput input)
    {
        // §16.6: answered unconditionally, so ahead of the operational gate below — the Pod only asks when its mirror is
        // stale, and a suspended pair's flags-only sync is exactly the honest answer. Never bracketed, so suppression
        // does not apply either: a request that raced a new gesture is filtered by the Pod, not withheld here.
        if (input.Kind == PodInputKind.ResyncRequest)
        {
            if (_operational)
            {
                _lastAudio = Audio.ReadState(); // answer from the settled value, as the end of a bracket does
            }

            SendStateSync(force: true);
            return;
        }

        // §3.15: this pair replaced a previous association, and frames the Pod sent for the old endpoint can still be in
        // flight — a drag's remaining deltas, or the ChangeEnd closing a bracket this pair never saw opened. Actuating
        // those on the new endpoint would apply the user's intent for one card to another. Swallow until the Pod shows a
        // bracket boundary: a ChangeStart (a genuinely new gesture, honoured from here on) or a ChangeEnd (the Pod's own
        // force-close of the old one, per src/Auris.Pod/CLAUDE.md §2.7, which is residue and dropped with the rest).
        if (_swallowingStaleInput)
        {
            if (input.Kind is not (PodInputKind.ChangeStart or PodInputKind.ChangeEnd))
            {
                _logger.LogDebug("Pair {Serial}<->{AudioId}: swallowed {Kind} left over from the previous pairing", Serial, AudioId, input.Kind);
                return;
            }

            _swallowingStaleInput = false;
            if (input.Kind == PodInputKind.ChangeEnd)
            {
                return; // nothing is open on this side to close
            }
        }

        if (!_operational)
        {
            return;
        }

        switch (input.Kind)
        {
            case PodInputKind.ChangeStart:
                _suppressing = true;
                MarkChangePacket();
                break;

            case PodInputKind.ChangeEnd:
                if (_suppressing)
                {
                    EndSuppression();
                }

                break; // stray ChangeEnd: harmless no-op (§3.6)

            case PodInputKind.VolumeChanged:
                if (_suppressing)
                {
                    MarkChangePacket();
                }

                Audio.SetVolume(input.Volume); // actuation is never throttled, only the echo is
                break;

            case PodInputKind.MuteToggled:
                if (_suppressing)
                {
                    MarkChangePacket();
                }

                Audio.SetMute(input.Muted);
                break;
        }
    }

    private void HandleAudioChanged()
    {
        if (!_operational)
        {
            return; // stale notification from a subscription already torn down
        }

        // The notification only says "something changed". Core Audio delivers it asynchronously, so its payload can be an
        // intermediate value from earlier in a drag; the settled value read now is what the Pod must converge to (§3.6).
        // A late echo then reads the same value as the resync already sent and is skipped as a duplicate.
        _lastAudio = Audio.ReadState();
        if (_suppressing)
        {
            return;
        }

        SendStateSync(force: false);
        Report();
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
            var sent = _podLive && SendStateSync(force: true);
            reply.TrySetResult(sent
                ? CommandResult.Ok(Snapshot(), "StateSync sent.")
                : CommandResult.Error(CommandStatus.Conflict, $"Pod {Serial} is not connected."));
            return;
        }

        if (!_operational)
        {
            reply.TrySetResult(CommandResult.Error(CommandStatus.Conflict,
                $"Pair {Serial}<->{AudioId} is not operational (pod live: {_podLive}, audio present: {_audioPresent})."));
            return;
        }

        // Actuated immediately like any other write; its confirmation follows the normal (possibly suppressed) path (§3.6).
        switch (command.Kind)
        {
            case PairCommandKind.SetVolume:
                Audio.SetVolume(command.Volume);
                break;
            case PairCommandKind.SetMute:
                Audio.SetMute(command.Muted);
                break;
            case PairCommandKind.ToggleMute:
                Audio.SetMute(!Audio.ReadState().Muted);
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

    private void EndSuppression()
    {
        CancelSuppression();
        _lastAudio = Audio.ReadState();
        SendStateSync(force: true); // exactly one authoritative resync, from the real settled value
        Report();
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
            return false;
        }

        if (!Pod.TrySend(in sync))
        {
            return false;
        }

        _lastSent = sync;
        return true;
    }

    private void Report() =>
        _inbox.Post(new PairStateReported(Serial, _operational, _operational ? _lastAudio : null));

    private PairStateInfo Snapshot() =>
        new(
            Serial,
            AudioId.ToString(),
            _operational ? PairChannelState.Operational : PairChannelState.Suspended,
            _suppressing,
            _operational ? _lastAudio.Volume : null,
            _operational ? _lastAudio.Muted : null);

    private enum MessageKind : byte
    {
        Availability,
        PodInput,
        AudioChanged,
        ChangeTimeout,
        Command,
    }

    /// <summary>Value-type message: Pod input and audio echoes arrive at touch-sampling rate (§4.1).</summary>
    private readonly record struct Message(
        MessageKind Kind,
        PodInput Input = default,
        bool PodLive = false,
        string? EndpointId = null,
        AudioIdentity? Identity = null,
        PairCommand? Command = null,
        TaskCompletionSource<CommandResult>? Reply = null);
}
