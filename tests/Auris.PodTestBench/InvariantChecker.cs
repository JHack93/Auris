using System.Diagnostics;
using Auris.Contracts.Protocol;

namespace Auris.PodTestBench;

/// <summary>
/// Watches the Pod's outbound stream for breaks in its own determinism, and says so the moment one
/// happens.
/// </summary>
/// <remarks>
/// The complementary half of the on-Pod debug screen (docs/pod/04-display-rendering.md §4.9). The
/// screen reports what the firmware knows about itself — drops, ring depth, stall clock; this
/// reports what the *wire* proves, which is the only place a frame lost between the two ends shows
/// up at all. Phase 5 runs for minutes at a rate no one can follow by eye, so the failures it
/// exists to catch have to be caught mechanically or they will not be caught.
/// <para>
/// It works because the simulated Pod's output is fully deterministic
/// (<c>src/Auris.Pod/src/core1/interaction_sim.c</c>): brackets are strictly nested and never
/// interleave, volume moves in exact <see cref="VolumeStepBp"/> steps, mute alternates, and every
/// gesture steps from the *displayed* value — the last confirmation if one has arrived, otherwise
/// where the previous gesture left it (docs/pod/02-usb-transport.md §2.8's three values). Each of those is an equation a dropped
/// or reordered frame breaks. A missing delta shows as a double-size step; a missing
/// <c>ChangeStart</c> shows as a delta outside a bracket; a missing <c>ChangeEnd</c> shows as a
/// <c>ChangeStart</c> on an open bracket.
/// </para>
/// <para>
/// Continuity is the one rule that is not unconditional, because the bench itself can legitimately
/// break it: <c>diverge</c> confirms a value the Pod never asked for, and <c>mid-bracket-probe</c>
/// feeds one it is required to ignore. Both make the *next* gesture start somewhere this checker
/// cannot predict, so continuity is separately switchable and off while either is in use. The
/// structural rules stay on regardless — nothing the bench can do should unnest a bracket.
/// </para>
/// </remarks>
internal sealed class InvariantChecker
{
    /// <summary>Must match <c>VOLUME_STEP_BP</c> in <c>interaction_sim.c</c>. A mismatch here would
    /// report every single step as a violation, which is loud enough to diagnose itself.</summary>
    public const int VolumeStepBp = 800;

    private readonly Lock _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    // Structural state.
    private bool _bracketOpen;
    private int _bracketDeltas;

    // Value tracking. `_displayed*` mirrors what the Pod's Core 1 holds as the DISPLAYED value:
    // the last confirmation if one landed, else the last thing a gesture moved it to.
    private ushort? _displayedVolume;
    private byte? _displayedMuted;
    private ushort? _lastDeltaVolume;
    private ushort? _displayedBeforeConfirm;
    private int _filterRaces;
    private bool _sessionOpen;
    private int _orphansDiscarded;
    private bool _sawVolumeThisBracket;

    // Counters worth having at the end of a long run, not just violations: a run that reports zero
    // violations and also zero brackets has proved nothing, and that is easy to do by accident.
    private int _brackets;
    private int _volumeDeltas;
    private int _muteDeltas;
    private int _resyncRequests;
    private int _confirmations;
    private int _filteredConfirmations;
    private double _maxBracketMs;
    private double _bracketStartMs;
    private double _maxInterFrameMs;
    private double _lastFrameMs;

    private readonly List<string> _violations = [];

    /// <summary>Whether the value-continuity rules run. Off while <c>diverge</c> or
    /// <c>mid-bracket-probe</c> is in use — see the remarks on the class.</summary>
    public bool ContinuityEnabled { get; set; } = true;

    public int ViolationCount
    {
        get { lock (_gate) { return _violations.Count; } }
    }

    /// <summary>Every StateSync the simulator actually puts on the wire. The checker has to know
    /// what was confirmed, because a confirmation is exactly what moves the base the next gesture
    /// steps from — without this, every adopted external change would read as a continuity
    /// break.</summary>
    public void NoteConfirmed(ushort volume, byte muted)
    {
        lock (_gate)
        {
            _confirmations++;

            // A confirmation that lands while a bracket is open does NOT move the Pod's displayed
            // value: the Pod filters Volume and Muted per-field for the duration of a gesture and
            // applies only Flags (commit f33c382 — Service suppresses so as not to spam, the Pod
            // filters so as to stay correct). Modelling Service's view alone made every one of
            // those reads as a continuity break, when the Pod was behaving exactly as specified.
            //
            // Measured on hardware under Phase 5 load: with the cycle gap at zero, 54 of 917
            // delivered external syncs (5.9%) landed inside a bracket despite the bench's own
            // suppression check — which is the race f33c382 argued could not be closed from the
            // Service side, since the decision and the frame in flight are separated by the link.
            if (_bracketOpen)
            {
                _filteredConfirmations++;
                return;
            }

            // Kept so a step that turns out to have come from the PRE-sync value can be recognised
            // for what it is. The Pod opens a bracket before its ChangeStart reaches the host, so a
            // sync sent inside that flight time is filtered by the Pod while the bench still
            // believes the gap is open. That window cannot be closed from this side either - it is
            // the same race, one layer down - so it is classified rather than modelled away.
            _displayedBeforeConfirm = _displayedVolume;
            _displayedVolume = volume;
            _displayedMuted = muted;
            _lastDeltaVolume = null;
        }
    }

    /// <summary>Told when the bench is about to do something the continuity rules cannot model, so
    /// the run reports "continuity suspended" rather than a wall of false violations.</summary>
    public void Resync()
    {
        lock (_gate)
        {
            _displayedVolume = null;
            _displayedMuted = null;
            _lastDeltaVolume = null;
        }
    }

    public void OnPodFrame(ControlMessageId id, ReadOnlySpan<byte> frame)
    {
        // Decoded outside the lock; ReadOnlySpan cannot cross into one that holds it anyway.
        ushort volume = 0;
        byte muted = 0;
        if (id == ControlMessageId.VolumeChanged && ControlFrame.TryDecode<VolumeChanged>(frame, out var v))
        {
            volume = v.Volume;
        }
        else if (id == ControlMessageId.MuteToggled && ControlFrame.TryDecode<MuteToggled>(frame, out var m))
        {
            muted = m.Muted;
        }

        lock (_gate)
        {
            // docs/service/16-pod-protocol.md §16.2: discard inbound frames on a transport until this
            // session's Handshake has arrived. A frame already handed to the endpoint when the
            // previous host died cannot be recalled, so a fresh session can receive exactly one
            // orphan ahead of the handshake - observed here as a ChangeEnd 5 ms before it. Judging
            // those frames against this session's state is judging them against a session they
            // were never part of.
            if (id == ControlMessageId.Handshake)
            {
                _sessionOpen = true;
                Reset();
                return;
            }

            if (!_sessionOpen)
            {
                _orphansDiscarded++;
                Console.WriteLine($"  [inv] pre-handshake {id} discarded (§16.2 orphan from a dead session)");
                return;
            }

            var now = _clock.Elapsed.TotalMilliseconds;
            if (_lastFrameMs > 0 && now - _lastFrameMs > _maxInterFrameMs)
            {
                _maxInterFrameMs = now - _lastFrameMs;
            }
            _lastFrameMs = now;

            switch (id)
            {
                case ControlMessageId.ChangeStart:
                    if (_bracketOpen)
                    {
                        Violation($"ChangeStart while a bracket is already open ({_bracketDeltas} deltas in) - a ChangeEnd went missing");
                    }
                    _bracketOpen = true;
                    _bracketDeltas = 0;
                    _sawVolumeThisBracket = false;
                    _bracketStartMs = now;
                    break;

                case ControlMessageId.VolumeChanged:
                    if (!_bracketOpen)
                    {
                        Violation($"VolumeChanged={volume} outside any bracket - a ChangeStart went missing");
                    }
                    _bracketDeltas++;
                    _volumeDeltas++;
                    CheckVolumeStep(volume);
                    _lastDeltaVolume = volume;
                    _displayedVolume = volume;
                    _sawVolumeThisBracket = true;
                    break;

                case ControlMessageId.MuteToggled:
                    if (!_bracketOpen)
                    {
                        Violation($"MuteToggled={muted} outside any bracket - a ChangeStart went missing");
                    }
                    _bracketDeltas++;
                    _muteDeltas++;
                    if (ContinuityEnabled && _displayedMuted is { } previous && muted == previous)
                    {
                        Violation($"MuteToggled={muted} repeats the displayed value - a toggle went missing or was not applied");
                    }
                    _displayedMuted = muted;
                    break;

                case ControlMessageId.ChangeEnd:
                    if (!_bracketOpen)
                    {
                        Violation("ChangeEnd with no bracket open - a ChangeStart went missing");
                    }
                    else
                    {
                        _brackets++;
                        var span = now - _bracketStartMs;
                        if (span > _maxBracketMs)
                        {
                            _maxBracketMs = span;
                        }
                        // A bracket carrying nothing is well-formed but pointless; under load it is
                        // the shape a swallowed delta leaves behind, so it is worth naming.
                        if (_bracketDeltas == 0)
                        {
                            Violation("empty bracket - ChangeStart/ChangeEnd with no delta between them");
                        }
                    }
                    _bracketOpen = false;
                    break;

                case ControlMessageId.ResyncRequest:
                    _resyncRequests++;
                    break;
            }

            // Unused today but cheap to keep honest: a volume bracket that closes without having
            // moved anything is covered by the empty-bracket rule above.
            _ = _sawVolumeThisBracket;
        }
    }

    private void CheckVolumeStep(ushort volume)
    {
        if (!ContinuityEnabled)
        {
            return;
        }

        // Within a bracket the previous delta is the base; at the first delta of a bracket the base
        // is the displayed value, which is what makes a lost ChangeEnd-to-ChangeStart gap visible.
        var basis = _lastDeltaVolume ?? _displayedVolume;
        if (basis is not { } from)
        {
            return;
        }

        var step = Math.Abs(volume - from);
        if (step == VolumeStepBp)
        {
            return;
        }

        // One step from where the display was BEFORE the last confirmation means the Pod filtered
        // that confirmation and stepped from its own value - the in-flight race above, not a lost
        // frame. Counted, because its rate is a genuine measurement of how wide that window is,
        // but not a violation: nothing was dropped and the Pod did the specified thing.
        if (_displayedBeforeConfirm is { } before && Math.Abs(volume - before) == VolumeStepBp)
        {
            _filterRaces++;
            _displayedBeforeConfirm = null;
            return;
        }

        // The simulator turns around ON the rail rather than clamping (it stopped emitting
        // duplicate values deliberately), so a reversal is still exactly one step and needs no
        // exemption. Anything else is a real gap.
        var multiple = step % VolumeStepBp == 0 ? $" ({step / VolumeStepBp} steps - that many deltas lost)" : "";
        Violation($"volume {from} -> {volume} is a step of {step}, expected {VolumeStepBp}{multiple}");
    }

    /// <summary>Clears per-session state at a Handshake. Cumulative counters and the violation log
    /// survive on purpose: a run that spans a session boundary should still report everything it
    /// saw, and a bracket left open by the previous session must not be charged to this one - the
    /// mirror image of the firmware bug where a stall clock survived the same boundary
    /// (docs/pod/02-usb-transport.md §2.7).</summary>
    private void Reset()
    {
        _bracketOpen = false;
        _bracketDeltas = 0;
        _displayedVolume = null;
        _displayedMuted = null;
        _lastDeltaVolume = null;
        _displayedBeforeConfirm = null;
    }

    private void Violation(string what)
    {
        _violations.Add($"[{_clock.Elapsed.TotalSeconds,8:F3}s] {what}");
        Console.WriteLine($"  !! INVARIANT: {what}");
    }

    public void PrintReport()
    {
        lock (_gate)
        {
            Console.WriteLine($"""
                  [inv] {_clock.Elapsed.TotalSeconds:F1}s observed
                  [inv] brackets {_brackets}, volume deltas {_volumeDeltas}, mute toggles {_muteDeltas}
                  [inv] confirmations in {_confirmations} (of which {_filteredConfirmations} landed mid-bracket and the Pod filters), ResyncRequests out {_resyncRequests}
                  [inv] longest bracket {_maxBracketMs:F0}ms, longest gap between frames {_maxInterFrameMs:F0}ms
                  [inv] pre-handshake orphans discarded {_orphansDiscarded} (§16.2)
                  [inv] in-flight filter races {_filterRaces} (Pod filtered a sync the bench thought it had sent into a gap - expected, not a fault)
                  [inv] continuity rules {(ContinuityEnabled ? "on" : "SUSPENDED")}
                  [inv] violations: {_violations.Count}
                """);

            foreach (var violation in _violations)
            {
                Console.WriteLine($"  [inv]   {violation}");
            }
        }
    }
}
