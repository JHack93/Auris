using System.Text.Json.Nodes;
using Auris.Contracts.Protocol;
using Auris.PodTestBench.Protocol;

namespace Auris.PodTestBench.Checks;

/// <summary>One broken rule, located at the frame that broke it.</summary>
public sealed record Violation(string Rule, string Text, double TimeMs, long FrameSeq)
{
    public JsonObject ToJson() => new() { ["rule"] = Rule, ["text"] = Text, ["t"] = TimeMs, ["frame"] = FrameSeq };
}

/// <summary>
/// Rules the Pod's outbound stream must keep whatever drives it — a finger, an injection, a load generator — checked
/// on every frame, so a dropped or reordered frame breaks an equation instead of having to catch an eye. Threadless;
/// opt-in, and each rule can be switched off by name.
/// </summary>
/// <remarks>
/// The rules hold for real input. Real touch sends absolute whole-percent values with any jump between them, and an
/// injection carries an absolute target replayed unchanged (docs/service/16-pod-protocol.md §16.1), so nothing here
/// predicts a step size — the 800 bp step of the deleted interaction simulator was exactly that mistake.
/// <list type="bullet">
/// <item><c>pre-handshake</c>: at most one Pod frame before the session's Handshake — the one orphan a dead host can leave in the endpoint (docs/service/16-pod-protocol.md §16.2).</item>
/// <item><c>not-controllable</c>: no bracket before the bench has confirmed <c>Paired</c> and <c>AudioAvailable</c> in this session (docs/pod/02-usb-transport.md §2.7).</item>
/// <item><c>delta-outside-bracket</c>, <c>nested-bracket</c>, <c>unmatched-end</c>, <c>empty-bracket</c>: bracket structure (docs/service/16-pod-protocol.md §16.3).</item>
/// <item><c>volume-range</c>: 0–10000. <c>volume-granularity</c>: a whole percent (100 bp), the arc's resolution, except an injected target.</item>
/// <item><c>mute-repeat</c>: a mute toggle changes the displayed value, except an injected one.</item>
/// <item><c>confirmation</c>, only while <see cref="ExpectConfirmations"/>: the first StateSync after a ChangeEnd confirms what that bracket asked for.</item>
/// </list>
/// </remarks>
public sealed class InvariantChecker
{
    public static readonly IReadOnlyList<string> Rules =
    [
        "pre-handshake", "not-controllable", "delta-outside-bracket", "nested-bracket", "unmatched-end", "empty-bracket",
        "volume-range", "volume-granularity", "mute-repeat", "confirmation",
    ];

    private const int VolumeGranularityBp = 100;

    private readonly List<Violation> _violations = [];
    private readonly HashSet<string> _disabled = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(ControlMessageId Kind, int Value)> _pendingInjections = new();

    // Per session.
    private bool _handshaked;
    private int _preHandshake;
    private bool _controllableConfirmed;
    private bool _bracketOpen;
    private int _bracketDeltas;
    private int? _bracketVolume;
    private int? _bracketMuted;
    private bool _awaitConfirmation;
    private int? _displayedMuted;
    private int? _displayedMutedBeforeConfirm;
    private int? _undecidedMuted; // a mid-bracket StateSync's Muted, seen before the bracket's first value said its kind

    public event Action<Violation>? Violated;

    /// <summary>Whether the <c>confirmation</c> rule runs: on while the test confirms each bracket as asked, off while it diverges or stays silent.</summary>
    public bool ExpectConfirmations { get; set; }

    public IReadOnlyList<Violation> Violations => _violations;

    public int Brackets { get; private set; }

    public int VolumeDeltas { get; private set; }

    public int MuteToggles { get; private set; }

    public int InjectionsMatched { get; private set; }

    public int Orphans { get; private set; }

    /// <summary>
    /// Mute toggles that repeat the confirmed value but follow the one displayed before that confirmation: the Pod opened
    /// its bracket before the confirmation arrived and filtered it (docs/pod/02-usb-transport.md §2.9, the echo-filter
    /// race). Counted, never a violation.
    /// </summary>
    public int FilterRaces { get; private set; }

    public void Enable(string rule, bool enabled)
    {
        if (!Rules.Contains(rule, StringComparer.OrdinalIgnoreCase))
        {
            throw new BenchException($"no rule '{rule}'; the rules are {string.Join(", ", Rules)}");
        }

        if (enabled)
        {
            _disabled.Remove(rule);
        }
        else
        {
            _disabled.Add(rule);
        }
    }

    /// <summary>Clears the violations and counters; the session being tracked is kept.</summary>
    public void Reset()
    {
        _violations.Clear();
        Brackets = VolumeDeltas = MuteToggles = InjectionsMatched = Orphans = FilterRaces = 0;
    }

    /// <summary>Starts from a session already under way, as the session tracker reports it, when checks are switched on mid-session.</summary>
    public void Prime(bool handshaked, bool controllable, bool bracketOpen)
    {
        StartSession();
        _handshaked = handshaked;
        _controllableConfirmed = controllable;
        _bracketOpen = bracketOpen;
    }

    public void Observe(FrameRecord frame)
    {
        if (frame.Direction == FrameDirection.Out)
        {
            ObserveOut(frame);
        }
        else
        {
            ObserveIn(frame);
        }
    }

    private void ObserveOut(FrameRecord frame)
    {
        switch (frame.Id)
        {
            case ControlMessageId.HandshakeRequest:
                StartSession();
                break;

            case ControlMessageId.SetVolume when frame.Decoded.WellFormed:
                _pendingInjections.Enqueue((ControlMessageId.VolumeChanged, Int(frame, "Volume")));
                break;

            case ControlMessageId.SetMute when frame.Decoded.WellFormed:
                _pendingInjections.Enqueue((ControlMessageId.MuteToggled, Int(frame, "Muted")));
                break;

            case ControlMessageId.StateSync when frame.Decoded.WellFormed:
                var volume = Int(frame, "Volume");
                var muted = Int(frame, "Muted");
                var flags = Enum.Parse<StateSyncFlags>(frame.Decoded.Fields["Flags"]!.GetValue<string>().Replace('|', ','));
                if (flags.HasFlag(StateSyncFlags.Paired) && flags.HasFlag(StateSyncFlags.AudioAvailable))
                {
                    _controllableConfirmed = true;
                }

                if (_awaitConfirmation)
                {
                    _awaitConfirmation = false;
                    if ((_bracketVolume is { } v && v != volume) || (_bracketMuted is { } m && m != muted))
                    {
                        Report("confirmation", frame,
                            $"StateSync Volume={volume} Muted={muted} after ChangeEnd, but the bracket asked for Volume={_bracketVolume?.ToString() ?? "-"} Muted={_bracketMuted?.ToString() ?? "-"}");
                    }
                }

                // Mid-bracket the Pod drops the field its gesture edits and keeps the other (docs/pod/02-usb-transport.md §2.7):
                // the mute shows during a volume bracket, not during a mute bracket. Before the bracket's first value the wire
                // does not say which it is, though the Pod knows: held until that value tells.
                if (!_bracketOpen || (_bracketVolume is not null && _bracketMuted is null))
                {
                    ShowMuted(muted);
                }
                else if (_bracketVolume is null && _bracketMuted is null)
                {
                    _undecidedMuted = muted;
                }

                break;
        }
    }

    private void ObserveIn(FrameRecord frame)
    {
        if (frame.Id == ControlMessageId.Handshake)
        {
            _handshaked = true;
            return;
        }

        if (!_handshaked)
        {
            Orphans++;
            if (++_preHandshake > 1)
            {
                Report("pre-handshake", frame, $"{frame.Name} is Pod frame {_preHandshake} before the session's Handshake; one orphan at most is possible (§16.2)");
            }

            return;
        }

        switch (frame.Id)
        {
            case ControlMessageId.ChangeStart:
                if (_bracketOpen)
                {
                    Report("nested-bracket", frame, $"ChangeStart while a bracket is open ({_bracketDeltas} deltas in): a ChangeEnd went missing");
                }

                if (!_controllableConfirmed)
                {
                    Report("not-controllable", frame, "ChangeStart before this session confirmed Paired and AudioAvailable");
                }

                _bracketOpen = true;
                _bracketDeltas = 0;
                _bracketVolume = null;
                _bracketMuted = null;
                _undecidedMuted = null;
                _awaitConfirmation = false;
                break;

            case ControlMessageId.VolumeChanged when frame.Decoded.WellFormed:
                var volume = Int(frame, "Volume");
                VolumeDeltas++;
                Delta(frame);
                var injectedVolume = MatchInjection(ControlMessageId.VolumeChanged, volume);
                if (volume > ProtocolInfo.VolumeFullScale)
                {
                    Report("volume-range", frame, $"VolumeChanged={volume} is above {ProtocolInfo.VolumeFullScale}");
                }
                else if (!injectedVolume && volume % VolumeGranularityBp != 0)
                {
                    Report("volume-granularity", frame, $"VolumeChanged={volume} is not a whole percent and matches no injection");
                }

                if (_bracketVolume is null && _bracketMuted is null && _undecidedMuted is { } undecided)
                {
                    ShowMuted(undecided); // a volume bracket after all: the Pod kept that mute
                }

                _undecidedMuted = null;
                _bracketVolume = volume;
                break;

            case ControlMessageId.MuteToggled when frame.Decoded.WellFormed:
                var muted = Int(frame, "Muted");
                MuteToggles++;
                Delta(frame);
                var injectedMute = MatchInjection(ControlMessageId.MuteToggled, muted);
                if (!injectedMute && _displayedMuted == muted)
                {
                    if (_displayedMutedBeforeConfirm is { } before && before != muted)
                    {
                        FilterRaces++;
                    }
                    else
                    {
                        Report("mute-repeat", frame, $"MuteToggled={muted} repeats the displayed value: a toggle went missing or was not applied");
                    }
                }

                _displayedMutedBeforeConfirm = null;
                _displayedMuted = muted;
                _bracketMuted = muted;
                _undecidedMuted = null; // a mute bracket: the Pod dropped it
                break;

            case ControlMessageId.ChangeEnd:
                if (!_bracketOpen)
                {
                    Report("unmatched-end", frame, "ChangeEnd with no bracket open: a ChangeStart went missing");
                    break;
                }

                Brackets++;
                if (_bracketDeltas == 0)
                {
                    Report("empty-bracket", frame, "ChangeStart/ChangeEnd with no delta between them");
                }

                _bracketOpen = false;
                _awaitConfirmation = ExpectConfirmations && _bracketDeltas > 0;
                break;
        }
    }

    private void Delta(FrameRecord frame)
    {
        if (!_bracketOpen)
        {
            Report("delta-outside-bracket", frame, $"{frame.Decoded.Text} outside any bracket: a ChangeStart went missing");
        }

        _bracketDeltas++;
    }

    private bool MatchInjection(ControlMessageId kind, int value)
    {
        if (_pendingInjections.TryPeek(out var head) && head.Kind == kind && head.Value == value)
        {
            _pendingInjections.Dequeue();
            InjectionsMatched++;
            return true;
        }

        return false;
    }

    private void StartSession()
    {
        _handshaked = false;
        _preHandshake = 0;
        _controllableConfirmed = false;
        _bracketOpen = false;
        _bracketDeltas = 0;
        _awaitConfirmation = false;
        _displayedMuted = null;
        _displayedMutedBeforeConfirm = null;
        _undecidedMuted = null;
        _pendingInjections.Clear();
    }

    private void ShowMuted(int muted)
    {
        _displayedMutedBeforeConfirm = _displayedMuted;
        _displayedMuted = muted;
    }

    private void Report(string rule, FrameRecord frame, string text)
    {
        if (_disabled.Contains(rule))
        {
            return;
        }

        var violation = new Violation(rule, text, frame.TimeMs, frame.Seq);
        _violations.Add(violation);
        Violated?.Invoke(violation);
    }

    private static int Int(FrameRecord frame, string field) => frame.Decoded.Fields[field]!.GetValue<int>();

    public JsonObject ToJson() => new()
    {
        ["violations"] = _violations.Count,
        ["disabled"] = new JsonArray(_disabled.Order().Select(r => (JsonNode?)r).ToArray()),
        ["expectConfirmations"] = ExpectConfirmations,
        ["brackets"] = Brackets,
        ["volumeDeltas"] = VolumeDeltas,
        ["muteToggles"] = MuteToggles,
        ["injectionsMatched"] = InjectionsMatched,
        ["injectionsPending"] = _pendingInjections.Count,
        ["orphans"] = Orphans,
        ["filterRaces"] = FilterRaces,
        ["last"] = _violations.Count == 0 ? null : _violations[^1].ToJson(),
    };
}
