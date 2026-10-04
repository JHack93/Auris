#if AURIS_DEV_TOOLS
using Auris.Contracts.Pipe;

namespace Auris.Nexus.Trace;

/// <summary>
/// The trace terminal's data model (docs/nexus/07-release-variants.md §7.3). Service hands out three event kinds and
/// fixes how they relate; this turns that stream into the indented, grouped shape a reader can follow, and does
/// nothing else — the rendering is the component's job, the grouping rules are here.
///
/// The rules that are not obvious, each straight from docs/nexus/07-release-variants.md §7.3:
/// <list type="bullet">
/// <item>The grouping key is <c>(serial, bracket)</c>, never arrival order — with <c>--all</c>, several Pods'
/// brackets interleave, so <c>bracket</c> alone would merge two Pods' gestures into one group.</item>
/// <item>A <c>bracket</c> is stamped on frames before any summary exists for it, so a group opens provisionally
/// on first sighting and has its header filled in when the summary arrives — not the other way round.</item>
/// <item>An event with no <c>bracket</c> at all is atomic: it renders flat and waits for nothing.</item>
/// <item><c>trace-dropped</c> is shown, never absorbed. Paired with a summary's frame count it is what lets the
/// view say "12 of 15 shown" instead of presenting a partial bracket as complete.</item>
/// </list>
/// </summary>
public sealed class TraceLog
{
    /// <summary>
    /// How many entries are kept. A frames-level trace of a single drag is dozens of lines a second, and this is
    /// a diagnostic window, not an archive: the oldest entries are dropped rather than growing without bound. A
    /// developer setting (<see cref="Settings.DevConnectionSettings"/>), fixed for this log's life.
    /// </summary>
    public const int DefaultCapacity = 2000;

    public TraceLog(int capacity = DefaultCapacity) => Capacity = capacity;

    public int Capacity { get; }

    private readonly Lock _gate = new();
    private readonly List<TraceEntry> _entries = [];
    private readonly Dictionary<(string Serial, long Bracket), TraceEntry> _groups = [];

    public event Action? Changed;

    /// <summary>Frames this session was not handed, cumulative — <c>trace-dropped</c>'s counts added up (docs/nexus/07-release-variants.md §7.3).</summary>
    public int DroppedCount { get; private set; }

    public IReadOnlyList<TraceEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    public void Add(TraceFrameInfo frame)
    {
        lock (_gate)
        {
            if (frame.Bracket is not { } bracket)
            {
                // No bracket key: atomic, renders flat, will never get a header.
                Append(TraceEntry.Atomic(frame));
                return;
            }

            var key = (frame.Serial, bracket);
            if (!_groups.TryGetValue(key, out var group))
            {
                // First sighting of this bracket. The group opens now, before its summary exists, and shows as
                // live until one arrives — which is the only way frames can be indented under it as they land.
                group = TraceEntry.OpenGroup(frame);
                _groups[key] = group;
                Append(group);
            }

            group.Frames.Add(frame);
        }

        Changed?.Invoke();
    }

    public void Add(TraceSummaryInfo summary)
    {
        lock (_gate)
        {
            if (summary.Bracket is { } bracket && _groups.TryGetValue((summary.Serial, bracket), out var group))
            {
                // The retrospective header for a group already on screen. Its frames stay where they are.
                group.Complete(summary);
            }
            else
            {
                // A summary with no group: either semantic level, where frames never arrive at all, or tracing
                // was armed mid-bracket. Both render as one closed line, which is what they are.
                Append(TraceEntry.Closed(summary));
            }
        }

        Changed?.Invoke();
    }

    public void Add(TraceDroppedInfo dropped)
    {
        lock (_gate)
        {
            DroppedCount += dropped.Count;
            Append(TraceEntry.Dropped(dropped.Count));
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Empties the view. Also used when the subscription changes: lines from the previous target would otherwise
    /// sit above the new ones looking like they belong to it.
    /// </summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _groups.Clear();
            DroppedCount = 0;
        }

        Changed?.Invoke();
    }

    private void Append(TraceEntry entry)
    {
        _entries.Add(entry);

        if (_entries.Count <= Capacity)
        {
            return;
        }

        var evicted = _entries[0];
        _entries.RemoveAt(0);

        // A group's index entry has to go with it, or a late summary would fill in a header no longer on screen.
        if (evicted.Bracket is { } bracket)
        {
            _groups.Remove((evicted.Serial, bracket));
        }
    }
}

public enum TraceEntryKind
{
    /// <summary>One occurrence with no bracket — flat, no header to wait for.</summary>
    Atomic,

    /// <summary>A bracket, open or closed, with its frames indented beneath it.</summary>
    Group,

    /// <summary>A <c>trace-dropped</c> notice.</summary>
    Dropped,
}

/// <summary>
/// One line in the terminal, plus whatever is indented under it. Mutable on purpose: a group is appended while
/// still open and gains its header later, which is the whole point of the provisional-group rule.
/// </summary>
public sealed class TraceEntry
{
    private TraceEntry(TraceEntryKind kind, string serial, DateTimeOffset timestamp, long? bracket)
    {
        Kind = kind;
        Serial = serial;
        Timestamp = timestamp;
        Bracket = bracket;
    }

    public TraceEntryKind Kind { get; }

    public string Serial { get; }

    public DateTimeOffset Timestamp { get; }

    public long? Bracket { get; }

    /// <summary>Set once the matching <c>trace-summary</c> lands; null while the bracket is still live.</summary>
    public TraceSummaryInfo? Summary { get; private set; }

    public TraceFrameInfo? Frame { get; private init; }

    public List<TraceFrameInfo> Frames { get; } = [];

    public int DroppedCount { get; private init; }

    public bool IsLive => Kind == TraceEntryKind.Group && Summary is null;

    /// <summary>
    /// True when fewer frames were delivered than the summary counted — the pairing with <c>trace-dropped</c>
    /// that lets the view say "12 of 15 shown" rather than showing a partial bracket as if it were whole.
    /// </summary>
    public bool IsUnderReported => Summary is { } s && Frames.Count > 0 && Frames.Count < s.FrameCount;

    public static TraceEntry Atomic(TraceFrameInfo frame) =>
        new(TraceEntryKind.Atomic, frame.Serial, frame.Ts, null) { Frame = frame };

    public static TraceEntry OpenGroup(TraceFrameInfo frame) =>
        new(TraceEntryKind.Group, frame.Serial, frame.Ts, frame.Bracket);

    public static TraceEntry Closed(TraceSummaryInfo summary)
    {
        var entry = new TraceEntry(TraceEntryKind.Group, summary.Serial, summary.Ts, summary.Bracket);
        entry.Complete(summary);
        return entry;
    }

    public static TraceEntry Dropped(int count) =>
        new(TraceEntryKind.Dropped, string.Empty, DateTimeOffset.Now, null) { DroppedCount = count };

    public void Complete(TraceSummaryInfo summary) => Summary = summary;
}
#endif
