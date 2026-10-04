using Auris.Contracts.Protocol;

namespace Auris.PodTestBench;

/// <summary>
/// The half of Auris Service that has behaviour of its own: it owns an authoritative
/// "audio endpoint" value, observes the Pod's change brackets, and speaks on its own initiative.
/// </summary>
/// <remarks>
/// Until this existed the bench only ever spoke when a human typed, so the Pod had never met a
/// Service that produces traffic unprompted. Two generators live here, and they are deliberately
/// separate mechanisms rather than one, because they exercise different branches of
/// docs/service/03-macro-architecture.md §3.6:
/// <list type="bullet">
/// <item><b>External feed</b> — the endpoint being moved by something else (another app, Windows'
/// own mixer). Unsolicited, on its own schedule, unrelated to anything the Pod is doing.</item>
/// <item><b>Post-ChangeEnd resync</b> — the single authoritative StateSync sent the moment echo
/// suppression lifts, read from the settled value.</item>
/// </list>
/// The suppression window between them is modelled too: while a bracket is open real Service
/// sends the Pod nothing at all, and an external change landing in that window only becomes
/// visible at the final resync — docs/service/03-macro-architecture.md §3.6 accepts that tradeoff explicitly. So the external feed goes
/// quiet during a bracket and folds its pending value into the resync, because a bench that kept
/// talking through a bracket would be testing a Service that does not exist.
/// </remarks>
internal sealed class ServiceSimulator(PodDevice device)
{
    private readonly Lock _gate = new();

    /// <summary>Told about every confirmation this simulator puts on the wire, since a
    /// confirmation is what moves the base the Pod's next gesture steps from. Set once at
    /// startup.</summary>
    public InvariantChecker? Checker { get; init; }

    // The authoritative endpoint value — what Windows would report if asked.
    private ushort _volume;
    private byte _muted;
    private StateSyncFlags _flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable;

    // The identity of that endpoint (docs/service/16-pod-protocol.md §16.4) — what the Pod draws its icon and its name label from.
    // Owned here rather than sent raw from the command loop for the same reason state-sync is:
    // a hand-typed name that the simulator did not know about would silently revert at the next
    // handshake, which is exactly the gap that made the Pod look broken when it was not.
    private AudioNameFlow _flow = AudioNameFlow.Capture;
    private string _alias = "Bench Microphone";

    // The Pod's own name (docs/service/16-pod-protocol.md §16.7). Empty by default, so the Pod shows its built-in fallback.
    private string _podName = "";

    // Rising-edge tracking for the AudioName triggers below. Starts clear because a Pod that has
    // not handshaked has been told nothing.
    private bool _identitySent;

    private bool _bracketOpen;
    private bool _sawChangeDuringBracket;

    private bool _resyncEnabled = true;
    private bool _answerResync = true;
    private int _divergeVolume;
    private bool _divergeMute;

    private Timer? _externalTimer;
    private int _externalStep = 1000;

    // Delays the post-ChangeEnd resync so it lands after the Pod has already opened its next
    // bracket. Real Service has no such delay by design, but its resync is not instantaneous
    // either — it is sent once the real endpoint has settled, and nothing in the protocol bounds
    // how long that takes. The Pod is then mid-gesture on a base that just became stale.
    private int _resyncDelayMs;
    private Timer? _resyncTimer;
    private ushort? _rawSyncOnDelta;

    /// <summary>Arms a one-shot StateSync sent the moment the next volume delta arrives — i.e.
    /// guaranteed to land mid-bracket, which is what tests the Pod's own echo filter.</summary>
    public void ArmMidBracketProbe(ushort volume)
    {
        lock (_gate)
        {
            _rawSyncOnDelta = volume;
        }
    }

    public bool ResyncEnabled
    {
        get { lock (_gate) { return _resyncEnabled; } }
        set { lock (_gate) { _resyncEnabled = value; } }
    }

    /// <summary>Whether a direct <c>ResyncRequest</c> is answered at all. Off models the last
    /// correction the Pod has any way of asking for going unanswered — a Service that is still
    /// reading the pipe (so nothing stalls, docs/service/16-pod-protocol.md §16.5 never triggers) but whose reply is lost or never
    /// produced. It is the end of the recovery chain: the mirror is then stale with nothing left
    /// that can correct it, and the Pod asks once and does not repeat (docs/pod/02-usb-transport.md §2.7).</summary>
    public bool AnswerResync
    {
        get { lock (_gate) { return _answerResync; } }
        set { lock (_gate) { _answerResync = value; } }
    }

    /// <summary>Applied to the value the Pod asked for when confirming it, to simulate Service
    /// clamping or another app having moved the endpoint during the gesture.</summary>
    public void SetDivergence(int volumeDelta, bool flipMute)
    {
        lock (_gate)
        {
            _divergeVolume = volumeDelta;
            _divergeMute = flipMute;
        }
    }

    public void SetResyncDelay(int ms)
    {
        lock (_gate)
        {
            _resyncDelayMs = ms;
        }
    }

    public void SetState(ushort volume, byte muted, StateSyncFlags flags)
    {
        bool name;
        lock (_gate)
        {
            _volume = volume;
            _muted = muted;
            name = IdentityDueLocked(flags);
            _flags = flags;
        }

        if (name)
        {
            SendAudioName("identity before state");
        }
        SendState("manual");
    }

    /// <summary>Changes what the Pod is told it is driving, and tells it. Sent unconditionally,
    /// which is the one deliberate departure from real Service — it only resends a name to a Pod
    /// that is currently paired, whereas this stays useful for poking the firmware directly.
    /// </summary>
    public void SetAudioIdentity(AudioNameFlow flow, string alias)
    {
        lock (_gate)
        {
            _flow = flow;
            _alias = alias;
            _identitySent = true;
        }

        SendAudioName("identity changed");
    }

    /// <summary>docs/service/16-pod-protocol.md §16.4's triggers, reduced to the two this bench can observe: <c>Paired</c> rising
    /// (a new pairing, or this session coming up at all) and <c>AudioAvailable</c> rising while
    /// paired (the endpoint coming back). A rename is sent directly by <see cref="SetAudioIdentity"/>.
    /// Losing <c>Paired</c> re-arms it, so a Pod told it is orphaned is always re-told what it is
    /// driving before it is given the controls again.</summary>
    private bool IdentityDueLocked(StateSyncFlags next)
    {
        if (!next.HasFlag(StateSyncFlags.Paired))
        {
            _identitySent = false;
            return false;
        }

        var wasPaired = _identitySent && _flags.HasFlag(StateSyncFlags.Paired);
        var audioRising = wasPaired
            && next.HasFlag(StateSyncFlags.AudioAvailable)
            && !_flags.HasFlag(StateSyncFlags.AudioAvailable);

        if (wasPaired && !audioRising)
        {
            return false;
        }

        _identitySent = true;
        return true;
    }

    /// <summary>Identity first, then state — the order real Service sends them in, and the reason
    /// it does: the Pod must already know what it is driving at the moment the controls appear,
    /// or it draws a microphone for a speaker for as long as it takes the name to arrive.</summary>
    private void SendStateWithIdentity(string why)
    {
        bool name;
        lock (_gate)
        {
            name = IdentityDueLocked(_flags);
        }

        if (name)
        {
            SendAudioName("identity before state");
        }
        SendState(why);
    }

    /// <summary>Generator A. Pushes an unsolicited StateSync on a timer, suppressed while a
    /// bracket is open.</summary>
    public void StartExternalFeed(int intervalMs, int step)
    {
        StopExternalFeed();
        lock (_gate)
        {
            _externalStep = step;
        }
        _externalTimer = new Timer(_ => ExternalTick(), null, intervalMs, intervalMs);
        Console.WriteLine($"  [gen-A] external feed every {intervalMs}ms, step {step}");
    }

    public void StopExternalFeed()
    {
        _externalTimer?.Dispose();
        _externalTimer = null;
    }

    private void ExternalTick()
    {
        bool suppressed;
        lock (_gate)
        {
            // Walk the endpoint, bouncing off the rails so it keeps producing visible movement.
            var next = _volume + _externalStep;
            if (next is < 0 or > ProtocolInfo.VolumeFullScale)
            {
                _externalStep = -_externalStep;
                next = _volume + _externalStep;
            }
            _volume = (ushort)Math.Clamp(next, 0, ProtocolInfo.VolumeFullScale);

            suppressed = _bracketOpen;
            if (suppressed)
            {
                // Held back deliberately: docs/service/03-macro-architecture.md §3.6's suppression window. It surfaces at the resync.
                _sawChangeDuringBracket = true;
            }
        }

        if (suppressed)
        {
            Console.WriteLine("  [gen-A] external change during bracket - held for the resync");
            return;
        }

        SendState("gen-A external");
    }

    /// <summary>Answers every Handshake with HandshakeRejected instead of the post-handshake
    /// state. Set from the command line (<c>--reject-handshake</c>).</summary>
    public bool RejectHandshake { get; init; }

    /// <summary>Feeds every Pod-originated frame in. Returns nothing — anything this decides to
    /// say goes out on its own.</summary>
    public void OnPodFrame(ControlMessageId id, ReadOnlySpan<byte> frame)
    {
        switch (id)
        {
            case ControlMessageId.Handshake when RejectHandshake:
                // As Service does for an incompatible Pod (docs/service/16-pod-protocol.md §16.2): no StateSync ever follows, so a
                // Pod on a trial boot after an update never confirms itself (docs/pod/10-firmware-update.md
                // §10.5) - the way to test that an unconfirmed image falls back.
                device.WriteFrame(ControlFrame.Encode(new HandshakeRejected { ExpectedProtocolVersion = ProtocolInfo.Version }));
                Console.WriteLine($"  -> HandshakeRejected ExpectedProtocolVersion={ProtocolInfo.Version}  [--reject-handshake]");
                break;

            case ControlMessageId.Handshake:
                // Real Service sends the composite Paired/AudioAvailable state straight after the
                // handshake (docs/service/06-entity-lifecycle.md §6.5) — the Pod emits nothing at all until it arrives. Preceded by
                // AudioName, because the Pod resets its identity on every session boundary and a
                // new session has been told nothing.
                lock (_gate)
                {
                    _identitySent = false;
                }
                SendPodName("first, as real Service sends it");
                SendStateWithIdentity("post-handshake");
                break;

            case ControlMessageId.ResyncRequest:
                // Answered by default, including while the resync generator is switched off:
                // "resync off" models Service losing a resync, not Service refusing to answer a
                // direct question, and conflating the two would leave the answer path untested.
                // `answer-resync off` is the separate, deliberate case — see AnswerResync.
                if (AnswerResync)
                {
                    SendState("answer to ResyncRequest");
                }
                else
                {
                    Console.WriteLine("  [gen-B] ResyncRequest IGNORED - Pod is on its own now");
                }
                break;

            case ControlMessageId.ChangeStart:
                lock (_gate)
                {
                    _bracketOpen = true;
                    _sawChangeDuringBracket = false;
                }
                break;

            case ControlMessageId.VolumeChanged when ControlFrame.TryDecode<VolumeChanged>(frame, out var v):
                ushort? raw;
                lock (_gate)
                {
                    _volume = (ushort)Math.Clamp(v.Volume + _divergeVolume, 0, ProtocolInfo.VolumeFullScale);
                    raw = _rawSyncOnDelta;
                    _rawSyncOnDelta = null;
                }

                // Fired on a delta because that is the only way to be *certain* a frame lands
                // inside a bracket: the cycle's phase shifts between runs, so hand-timing a
                // command from the driver is guesswork. Deliberately does not touch the
                // authoritative state, so if the Pod filters this value it can never reappear
                // through a later resync and give a false pass.
                if (raw.HasValue)
                {
                    var probe = new StateSync { Volume = raw.Value, Muted = _muted, Flags = _flags };
                    device.WriteFrame(ControlFrame.Encode(in probe));
                    Console.WriteLine($"  -> StateSync Volume={probe.Volume}  [MID-BRACKET PROBE - should be filtered]");
                }
                break;

            case ControlMessageId.MuteToggled when ControlFrame.TryDecode<MuteToggled>(frame, out var m):
                lock (_gate)
                {
                    _muted = _divergeMute ? (byte)(m.Muted == 0 ? 1 : 0) : m.Muted;
                }
                break;

            case ControlMessageId.ChangeEnd:
                bool resync;
                bool folded;
                lock (_gate)
                {
                    _bracketOpen = false;
                    folded = _sawChangeDuringBracket;
                    _sawChangeDuringBracket = false;
                    resync = _resyncEnabled;
                }

                // Generator B: one authoritative StateSync, read from the settled value, the
                // moment suppression lifts. Exactly one — not one per delta received.
                if (resync)
                {
                    var why = folded ? "gen-B resync (incl. held external change)" : "gen-B resync";
                    int delay;
                    lock (_gate)
                    {
                        delay = _resyncDelayMs;
                    }

                    if (delay > 0)
                    {
                        Console.WriteLine($"  [gen-B] resync delayed {delay}ms - will land mid-gesture");
                        _resyncTimer?.Dispose();
                        _resyncTimer = new Timer(_ => SendState(why + ", LATE"), null, delay, Timeout.Infinite);
                    }
                    else
                    {
                        SendState(why);
                    }
                }
                else
                {
                    Console.WriteLine("  [gen-B] resync disabled - bracket left unconfirmed");
                }
                break;
        }
    }

    /// <summary>Changes the Pod's own name and tells it, as <c>set-name --serial</c> does (docs/service/16-pod-protocol.md §16.7).</summary>
    public void SetPodName(string name)
    {
        lock (_gate)
        {
            _podName = name;
        }

        SendPodName("renamed");
    }

    private void SendPodName(string why)
    {
        PodName name;
        lock (_gate)
        {
            name = new PodName { Name = PodNameText.FromString(_podName) };
        }

        device.WriteFrame(ControlFrame.Encode(in name));
        Console.WriteLine($"  -> PodName Name=\"{PodNameText.ToString(in name.Name)}\"  [{why}]");
    }

    private void SendAudioName(string why)
    {
        AudioName name;
        lock (_gate)
        {
            name = new AudioName { Flow = _flow, Alias = AudioAlias.FromString(_alias) };
        }

        device.WriteFrame(ControlFrame.Encode(in name));
        Console.WriteLine($"  -> AudioName Flow={name.Flow}, Alias=\"{AudioAlias.ToString(in name.Alias)}\"  [{why}]");
    }

    private void SendState(string why)
    {
        StateSync sync;
        lock (_gate)
        {
            sync = new StateSync { Volume = _volume, Muted = _muted, Flags = _flags };
        }

        device.WriteFrame(ControlFrame.Encode(in sync));
        Checker?.NoteConfirmed(sync.Volume, sync.Muted);
        Console.WriteLine($"  -> StateSync Volume={sync.Volume}, Muted={sync.Muted}, Flags={sync.Flags}  [{why}]");
    }
}
