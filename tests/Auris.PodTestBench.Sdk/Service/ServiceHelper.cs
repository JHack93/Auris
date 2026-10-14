using System.Text.Json.Nodes;
using Auris.Contracts.Protocol;
using Auris.PodTestBench.Observation;
using Auris.PodTestBench.Protocol;
using Auris.PodTestBench.Tracing;
using Auris.PodTestBench.Transport;

namespace Auris.PodTestBench.Service;

/// <summary>What happens when the Pod's <c>Handshake</c> arrives.</summary>
public enum HandshakePolicy
{
    /// <summary>Nothing: the Pod waits for whatever the caller sends.</summary>
    Off,

    /// <summary>As Service: a compatible Pod is introduced (<c>PodName</c>, <c>AudioName</c>, <c>StateSync</c>), an incompatible one rejected.</summary>
    Accept,

    /// <summary>Always <c>HandshakeRejected</c>, with <see cref="ServiceHelper.RejectVersion"/>: a trial image then never confirms (docs/pod/10-firmware-update.md §10.5).</summary>
    Reject,
}

/// <summary>What follows the Pod's <c>ChangeEnd</c>: the one authoritative <c>StateSync</c> Service sends when echo suppression lifts (docs/service/03-macro-architecture.md §3.6).</summary>
public enum ResyncPolicy
{
    Off,

    /// <summary>Confirms what the bracket asked for.</summary>
    Match,

    /// <summary>Confirms something else: the asked volume plus <see cref="ServiceHelper.DivergeVolume"/>, mute flipped when asked — an endpoint that clamped, or moved meanwhile.</summary>
    Diverge,
}

/// <summary>The helper's policies, as <see cref="ServiceHelper.Policies"/> reads and writes them.</summary>
public sealed record PolicySet(
    bool ConnectOnAttach,
    HandshakePolicy Handshake,
    ushort RejectVersion,
    int HandshakeDelayMs,
    ResyncPolicy Resync,
    int ResyncDelayMs,
    int DivergeVolume,
    bool DivergeMute,
    bool AnswerResyncRequests,
    int AnswerDelayMs);

/// <summary>
/// The Service-like conveniences, as explicit helpers over the bench and opt-in policies — never a Service running on
/// its own. It holds the values an audio endpoint would report and sends them in Service's order and on Service's
/// triggers, because a bench that diverges from Service there makes working firmware look broken
/// (docs/pod/02-usb-transport.md §2.9, harness lessons). Every policy starts off; <see cref="EnableAll"/> turns on the
/// set that makes the bench behave like Service.
/// </summary>
public sealed class ServiceHelper : IDisposable
{
    private readonly PodBench _bench;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);

    // The endpoint's values: what Windows would report if asked.
    private ushort _volume = 2000;
    private byte _muted;
    private StateSyncFlags _flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable;
    private AudioNameFlow _flow = AudioNameFlow.Capture;
    private string _alias = "Bench Microphone";
    private string _podName = "";

    // docs/service/16-pod-protocol.md §16.4's rising edges: clear until this session has been told what it drives.
    private bool _identitySent;
    private StateSyncFlags _lastSentFlags;

    private bool _connecting;
    private bool _heldExternalChange;
    private ITimer? _external;
    private int _externalStep;
    private int _externalIntervalMs;
    private ushort? _probe;

    public ServiceHelper(PodBench bench)
    {
        _bench = bench;
        _bench.FrameObserved += OnFrame;
        _bench.Attached += OnAttached;
        _bench.AddStateSection("service", ToJson);
    }

    /// <summary>Whether a newly attached Pod is handshaked and introduced at once, as Service does the instant it has a transport (docs/service/16-pod-protocol.md §16.2).</summary>
    public bool ConnectOnAttach { get; set; }

    public HandshakePolicy Handshake { get; set; }

    public ushort RejectVersion { get; set; } = ProtocolInfo.Version;

    /// <summary>How long the answer to a <c>Handshake</c> waits.</summary>
    public int HandshakeDelayMs { get; set; }

    public ResyncPolicy Resync
    {
        get;
        set
        {
            field = value;
            UpdateExpectations();
        }
    }

    public int ResyncDelayMs { get; set; }

    public int DivergeVolume { get; set; }

    public bool DivergeMute { get; set; }

    /// <summary>Whether a direct <c>ResyncRequest</c> is answered; Service answers unconditionally (docs/service/16-pod-protocol.md §16.6).</summary>
    public bool AnswerResyncRequests { get; set; }

    public int AnswerDelayMs { get; set; }

    /// <summary>The policies that make the bench behave like Service: accept handshakes, confirm brackets as asked, answer every request.</summary>
    public void EnableAll()
    {
        ConnectOnAttach = true;
        Handshake = HandshakePolicy.Accept;
        HandshakeDelayMs = 0;
        Resync = ResyncPolicy.Match;
        ResyncDelayMs = 0;
        DivergeVolume = 0;
        DivergeMute = false;
        AnswerResyncRequests = true;
        AnswerDelayMs = 0;
        Note("policy", "Service-like: handshakes accepted, brackets confirmed as asked, requests answered");
    }

    /// <summary>Every policy as one value, so a caller that needs its own (the scenario suite) can put the previous ones back.</summary>
    public PolicySet Policies
    {
        get => new(ConnectOnAttach, Handshake, RejectVersion, HandshakeDelayMs, Resync, ResyncDelayMs, DivergeVolume, DivergeMute, AnswerResyncRequests, AnswerDelayMs);
        set
        {
            (ConnectOnAttach, Handshake, RejectVersion, HandshakeDelayMs) = (value.ConnectOnAttach, value.Handshake, value.RejectVersion, value.HandshakeDelayMs);
            (DivergeVolume, DivergeMute, ResyncDelayMs, Resync) = (value.DivergeVolume, value.DivergeMute, value.ResyncDelayMs, value.Resync);
            (AnswerResyncRequests, AnswerDelayMs) = (value.AnswerResyncRequests, value.AnswerDelayMs);
            Note("policy", "policies restored");
        }
    }

    public void DisableAll()
    {
        ConnectOnAttach = false;
        Handshake = HandshakePolicy.Off;
        Resync = ResyncPolicy.Off;
        AnswerResyncRequests = false;
        StopExternal();
        Note("policy", "all policies off: the bench sends only what it is asked to");
    }

    // ---------------------------------------------------------------- explicit helpers

    /// <summary>
    /// <c>HandshakeRequest</c>, then the Pod's <c>Handshake</c>; a compatible Pod is then introduced and an incompatible
    /// one rejected, as Service does — unless the handshake policy rejects. Returns the Pod's <c>Handshake</c>.
    /// </summary>
    public async Task<FrameRecord> ConnectAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _connecting = true;
        }

        try
        {
            var cursor = _bench.Cursor;
            await _bench.SendAsync(new HandshakeRequest(), cancellationToken);
            var handshake = await _bench.ExpectAsync(FrameMatch.Parse("in Handshake"), timeout, cursor, cancellationToken);
            await AnswerHandshakeAsync(handshake, cancellationToken);
            return handshake;
        }
        finally
        {
            lock (_gate)
            {
                _connecting = false;
            }
        }
    }

    /// <summary><c>PodName</c> → <c>AudioName</c> (when paired) → <c>StateSync</c>: what a Pod is told when it goes live (docs/service/16-pod-protocol.md §16.7).</summary>
    public async Task IntroduceAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _identitySent = false;
            _lastSentFlags = StateSyncFlags.None;
        }

        await SendPodNameAsync("introduction", cancellationToken);
        await SendStateWithIdentityAsync("introduction", cancellationToken);
    }

    /// <summary>Changes the endpoint's values and tells the Pod, its identity first when a trigger of docs/service/16-pod-protocol.md §16.4 fires.</summary>
    public async Task SetStateAsync(ushort? volume, byte? muted, StateSyncFlags? flags, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _volume = volume ?? _volume;
            _muted = muted ?? _muted;
            _flags = flags ?? _flags;
        }

        await SendStateWithIdentityAsync("set", cancellationToken);
    }

    /// <summary>Changes what the Pod drives and tells it at once, as a rename does (docs/service/16-pod-protocol.md §16.4).</summary>
    public async Task SetAudioIdentityAsync(AudioNameFlow flow, string alias, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _flow = flow;
            _alias = alias;
            _identitySent = true;
        }

        await SendAudioNameAsync("renamed", cancellationToken);
    }

    /// <summary>The Pod's own name; empty is "no saved name" (docs/service/16-pod-protocol.md §16.7).</summary>
    public async Task SetPodNameAsync(string name, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _podName = name;
        }

        await SendPodNameAsync("renamed", cancellationToken);
    }

    /// <summary>One <c>StateSync</c> of the current values.</summary>
    public Task<SendResult> SendStateAsync(string why, CancellationToken cancellationToken = default)
    {
        StateSync sync;
        lock (_gate)
        {
            sync = new StateSync { Volume = _volume, Muted = _muted, Flags = _flags };
            _lastSentFlags = _flags;
        }

        Note("service", $"StateSync Volume={sync.Volume} Muted={sync.Muted} Flags={sync.Flags} ({why})");
        return SendSequencedAsync(ControlFrame.Encode(in sync), cancellationToken);
    }

    // ---------------------------------------------------------------- generators

    /// <summary>
    /// An endpoint moved by something else: an unsolicited <c>StateSync</c> every <paramref name="intervalMs"/>,
    /// walking the volume by <paramref name="step"/>. Quiet while a bracket is open — a change then is held and goes out
    /// with the resync. Service holds a foreign volume change only during a volume bracket and forwards it during a mute
    /// one (docs/service/03-macro-architecture.md §3.6); a mute bracket lasts one burst of frames, so holding there too
    /// changes nothing this feed can show.
    /// </summary>
    public void StartExternal(int intervalMs, int step)
    {
        if (intervalMs <= 0 || step <= 0)
        {
            throw new BenchException("the external feed needs a positive interval and step");
        }

        StopExternal();
        lock (_gate)
        {
            _externalStep = step;
            _externalIntervalMs = intervalMs;
            _external = _bench.Time.CreateTimer(_ => ExternalTick(), null, TimeSpan.FromMilliseconds(intervalMs), TimeSpan.FromMilliseconds(intervalMs));
        }

        UpdateExpectations();
        Note("gen", $"external feed every {intervalMs} ms, step {step}");
    }

    public void StopExternal()
    {
        ITimer? timer;
        lock (_gate)
        {
            timer = _external;
            _external = null;
        }

        if (timer is not null)
        {
            timer.Dispose();
            Note("gen", "external feed off");
        }

        UpdateExpectations();
    }

    /// <summary>A one-shot <c>StateSync</c> carrying <paramref name="volume"/>, sent the moment the next <c>VolumeChanged</c>
    /// arrives — certain to land mid-bracket, which the Pod must filter (docs/pod/02-usb-transport.md §2.7). It does not
    /// touch the endpoint's values, so a value the Pod filtered can never come back through a later resync.</summary>
    public void ArmProbe(ushort volume)
    {
        lock (_gate)
        {
            _probe = volume;
        }

        Note("gen", $"mid-bracket probe armed: StateSync Volume={volume} on the next VolumeChanged");
    }

    private void ExternalTick()
    {
        bool held;
        lock (_gate)
        {
            var next = _volume + _externalStep;
            if (next is < 0 or > ProtocolInfo.VolumeFullScale)
            {
                _externalStep = -_externalStep;
                next = _volume + _externalStep;
            }

            _volume = (ushort)Math.Clamp(next, 0, ProtocolInfo.VolumeFullScale);
            held = _bench.Session.BracketOpen;
            _heldExternalChange |= held;
        }

        if (held)
        {
            Note("gen", "external change during a bracket: held for the resync");
            return;
        }

        Fire(ct => SendStateAsync("external", ct));
    }

    // ---------------------------------------------------------------- policies

    private void OnAttached(IBenchTransport transport)
    {
        if (ConnectOnAttach)
        {
            Fire(ct => ConnectAsync(TimeSpan.FromSeconds(3), ct));
        }
    }

    private void OnFrame(FrameRecord frame)
    {
        if (frame.Direction != FrameDirection.In)
        {
            return;
        }

        switch (frame.Id)
        {
            case ControlMessageId.Handshake:
                bool connecting;
                lock (_gate)
                {
                    connecting = _connecting;
                }

                if (!connecting && Handshake != HandshakePolicy.Off)
                {
                    Fire(ct => AnswerHandshakeAsync(frame, ct));
                }

                break;

            case ControlMessageId.VolumeChanged when frame.Decoded.WellFormed:
                ushort? probe;
                StateSyncFlags flags;
                byte muted;
                lock (_gate)
                {
                    var asked = frame.Decoded.Fields["Volume"]!.GetValue<int>();
                    _volume = (ushort)Math.Clamp(asked + (Resync == ResyncPolicy.Diverge ? DivergeVolume : 0), 0, ProtocolInfo.VolumeFullScale);
                    probe = _probe;
                    _probe = null;
                    flags = _flags;
                    muted = _muted;
                }

                if (probe is { } value)
                {
                    Note("gen", $"mid-bracket probe: StateSync Volume={value}, which the Pod must filter");
                    Fire(ct => SendSequencedAsync(ControlFrame.Encode(new StateSync { Volume = value, Muted = muted, Flags = flags }), ct));
                }

                break;

            case ControlMessageId.MuteToggled when frame.Decoded.WellFormed:
                lock (_gate)
                {
                    var asked = (byte)frame.Decoded.Fields["Muted"]!.GetValue<int>();
                    _muted = Resync == ResyncPolicy.Diverge && DivergeMute ? (byte)(asked == 0 ? 1 : 0) : asked;
                }

                break;

            case ControlMessageId.ChangeEnd when Resync != ResyncPolicy.Off:
                bool folded;
                lock (_gate)
                {
                    folded = _heldExternalChange;
                    _heldExternalChange = false;
                }

                var delay = ResyncDelayMs;
                Fire(async ct =>
                {
                    if (delay > 0)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(delay), _bench.Time, ct);
                    }

                    await SendStateAsync((folded ? "resync, with the held external change" : "resync") + (delay > 0 ? $", {delay} ms late" : ""), ct);
                });
                break;

            case ControlMessageId.ResyncRequest:
                if (!AnswerResyncRequests)
                {
                    Note("policy", "ResyncRequest not answered");
                    break;
                }

                var answerDelay = AnswerDelayMs;
                Fire(async ct =>
                {
                    if (answerDelay > 0)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(answerDelay), _bench.Time, ct);
                    }

                    await SendStateAsync("answer to ResyncRequest", ct);
                });
                break;
        }
    }

    private async Task AnswerHandshakeAsync(FrameRecord handshake, CancellationToken cancellationToken)
    {
        if (HandshakeDelayMs > 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(HandshakeDelayMs), _bench.Time, cancellationToken);
        }

        if (Handshake == HandshakePolicy.Reject)
        {
            Note("policy", $"rejecting the handshake, ExpectedProtocolVersion={RejectVersion}");
            await SendSequencedAsync(ControlFrame.Encode(new HandshakeRejected { ExpectedProtocolVersion = RejectVersion }), cancellationToken);
            return;
        }

        var version = handshake.Decoded.Fields["ProtocolVersion"]?.GetValue<int>();
        if (version != ProtocolInfo.Version)
        {
            // As Service: an exact match or a rejection naming the version it speaks (docs/service/16-pod-protocol.md §16.2).
            Note("service", $"Pod speaks protocol {version?.ToString() ?? "?"}; rejecting with {ProtocolInfo.Version}");
            await SendSequencedAsync(ControlFrame.Encode(new HandshakeRejected { ExpectedProtocolVersion = ProtocolInfo.Version }), cancellationToken);
            return;
        }

        await IntroduceAsync(cancellationToken);
    }

    // ---------------------------------------------------------------- sending

    private async Task SendStateWithIdentityAsync(string why, CancellationToken cancellationToken)
    {
        bool identity;
        lock (_gate)
        {
            identity = IdentityDueLocked();
        }

        if (identity)
        {
            await SendAudioNameAsync("identity before state", cancellationToken);
        }

        await SendStateAsync(why, cancellationToken);
    }

    /// <summary>docs/service/16-pod-protocol.md §16.4: <c>Paired</c> rising, or <c>AudioAvailable</c> rising while paired. Losing <c>Paired</c> re-arms it.</summary>
    private bool IdentityDueLocked()
    {
        if (!_flags.HasFlag(StateSyncFlags.Paired))
        {
            _identitySent = false;
            return false;
        }

        var audioRising = _flags.HasFlag(StateSyncFlags.AudioAvailable) && !_lastSentFlags.HasFlag(StateSyncFlags.AudioAvailable);
        if (_identitySent && !audioRising)
        {
            return false;
        }

        _identitySent = true;
        return true;
    }

    private Task<SendResult> SendAudioNameAsync(string why, CancellationToken cancellationToken)
    {
        AudioName name;
        lock (_gate)
        {
            name = new AudioName { Flow = _flow, Alias = AudioAlias.FromString(_alias) };
        }

        Note("service", $"AudioName Flow={name.Flow} Alias=\"{AudioAlias.ToString(in name.Alias)}\" ({why})");
        return SendSequencedAsync(ControlFrame.Encode(in name), cancellationToken);
    }

    private Task<SendResult> SendPodNameAsync(string why, CancellationToken cancellationToken)
    {
        PodName name;
        lock (_gate)
        {
            name = new PodName { Name = PodNameText.FromString(_podName) };
        }

        Note("service", $"PodName Name=\"{PodNameText.ToString(in name.Name)}\" ({why})");
        return SendSequencedAsync(ControlFrame.Encode(in name), cancellationToken);
    }

    // One helper send at a time, so a sequence (PodName, AudioName, StateSync) is never interleaved with another.
    private async Task<SendResult> SendSequencedAsync(byte[] frame, CancellationToken cancellationToken)
    {
        await _sendGate.WaitAsync(cancellationToken);
        try
        {
            return await _bench.SendFrameAsync(frame, cancellationToken);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>Runs a policy's reaction off the reader's thread; a failure is traced, never thrown into the reader.</summary>
    private void Fire(Func<CancellationToken, Task> action) =>
        _ = Task.Run(async () =>
        {
            try
            {
                await action(CancellationToken.None);
            }
            catch (Exception ex) when (ex is BenchException or IOException or OperationCanceledException)
            {
                Note("policy", $"reaction failed: {ex.Message}");
            }
        });

    /// <summary>The <c>confirmation</c> invariant holds only while every bracket is confirmed as asked and nothing else moves the endpoint.</summary>
    private void UpdateExpectations()
    {
        bool external;
        lock (_gate)
        {
            external = _external is not null;
        }

        _bench.Checker.ExpectConfirmations = Resync == ResyncPolicy.Match && !external;
    }

    // Every helper action notes itself, so this is also where waits on the helper's part of the state are re-checked.
    private void Note(string kind, string text)
    {
        _bench.Trace.Write(TraceLayer.Bench, kind, text);
        _bench.NotifyChanged();
    }

    public JsonObject ToJson()
    {
        lock (_gate)
        {
            return new JsonObject
            {
                ["endpoint"] = new JsonObject
                {
                    ["volume"] = (int)_volume,
                    ["muted"] = (int)_muted,
                    ["flags"] = _flags.ToString().Replace(", ", "|"),
                    ["flow"] = _flow.ToString(),
                    ["alias"] = _alias,
                    ["podName"] = _podName,
                },
                ["policy"] = new JsonObject
                {
                    ["connectOnAttach"] = ConnectOnAttach,
                    ["handshake"] = Handshake.ToString(),
                    ["rejectVersion"] = Handshake == HandshakePolicy.Reject ? (int)RejectVersion : null,
                    ["handshakeDelayMs"] = HandshakeDelayMs,
                    ["resync"] = Resync.ToString(),
                    ["resyncDelayMs"] = ResyncDelayMs,
                    ["divergeVolume"] = Resync == ResyncPolicy.Diverge ? DivergeVolume : null,
                    ["divergeMute"] = Resync == ResyncPolicy.Diverge ? DivergeMute : null,
                    ["answerResyncRequests"] = AnswerResyncRequests,
                    ["answerDelayMs"] = AnswerDelayMs,
                },
                ["generators"] = new JsonObject
                {
                    ["external"] = _external is null ? null : new JsonObject { ["intervalMs"] = _externalIntervalMs, ["step"] = Math.Abs(_externalStep) },
                    ["probe"] = (int?)_probe,
                },
            };
        }
    }

    public void Dispose()
    {
        _bench.FrameObserved -= OnFrame;
        _bench.Attached -= OnAttached;
        StopExternal();
    }
}
