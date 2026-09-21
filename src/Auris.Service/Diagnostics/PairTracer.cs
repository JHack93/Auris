using System.Diagnostics;
using Auris.Contracts.Pipe;

// System.Diagnostics is here for ConditionalAttribute and brings its own TraceLevel with it.
using TraceLevel = Auris.Contracts.Pipe.TraceLevel;

namespace Auris.Service.Diagnostics;

/// <summary>Fan-out of trace events to the sessions that asked for them (src/Auris.Service/CLAUDE.md §20.4).</summary>
public interface ITraceBroadcaster
{
    void BroadcastTrace(string serial, TraceLevel level, string eventName, object data);
}

/// <summary>
/// One AurisPair's trace tap (src/Auris.Service/CLAUDE.md §20). Owned by that pair's loop and touched by nothing else,
/// so nothing here needs synchronization — the level is delivered as a mailbox message like any other input.
///
/// **Every emit method is <see cref="ConditionalAttribute"/> on <c>AURIS_DEV_TOOLS</c>**, so in a Release build the
/// compiler removes the call sites *and* their argument expressions (§20.5). That is what keeps AurisPair's hot path
/// free of <c>#if</c>: the state machine reads as ordinary code, and a configuration that must not trace cannot,
/// because the calls are not in the binary. In a Dev-Release with tracing off, the guard below is a field compare
/// against a value already in cache, and nothing is constructed past it.
/// </summary>
public sealed class PairTracer(string serial, ITraceBroadcaster broadcaster, TimeProvider timeProvider)
{
    private long _seq;
    private long _brackets;
    private OpenBracket? _open;

    /// <summary>
    /// Set from the pair's loop when subscriptions change (§20.4). Off is the default and the normal state: nothing is
    /// produced at all until some session asks, and production stops when the last one leaves.
    /// </summary>
    public TraceLevel Level { get; set; } = TraceLevel.Off;

    /// <summary>
    /// A frame or decision, reported only at <see cref="TraceLevel.Frames"/> — the "what actually crossed the link"
    /// half of §20.2. Inside a bracket it carries that bracket's id, so a viewer indents it under the right group.
    /// </summary>
    [Conditional("AURIS_DEV_TOOLS")]
    public void Frame(TraceOrigin origin, string @event, string? detail = null, double? volume = null, bool? muted = null)
    {
        if (Level != TraceLevel.Frames)
        {
            return;
        }

        Emit(TraceLevel.Frames, PipeEventNames.TraceFrame,
            new TraceFrameInfo(serial, ++_seq, timeProvider.GetUtcNow(), _open?.Id, origin, @event, detail, volume, muted));
    }

    /// <summary>
    /// An occurrence that is already atomic — a handshake verdict, a forced resync, a suspension, an endpoint fault.
    /// There is nothing to bundle, so it is reported identically at both levels, with a null bracket that tells a
    /// viewer no header is coming for it (§20.3).
    /// </summary>
    [Conditional("AURIS_DEV_TOOLS")]
    public void Atomic(TraceOrigin origin, string @event, string? detail = null, double? volume = null, bool? muted = null)
    {
        if (Level == TraceLevel.Off)
        {
            return;
        }

        var now = timeProvider.GetUtcNow();
        Emit(Level, PipeEventNames.TraceSummary,
            new TraceSummaryInfo(serial, ++_seq, now, null, origin, @event, BracketOutcome.Completed, detail,
                null, volume, null, muted, now, now, 1, Partial: false));
    }

    /// <summary>A change bracket opened: the id issued here is what every frame in it carries and what its summary repeats.</summary>
    [Conditional("AURIS_DEV_TOOLS")]
    public void BracketOpen(double? volume, bool? muted)
    {
        if (Level == TraceLevel.Off)
        {
            return;
        }

        var now = timeProvider.GetUtcNow();
        _open = new OpenBracket(++_brackets, now, now, 0, volume, muted, volume, muted, Partial: false);
        Frame(TraceOrigin.Pod, "change-start", volume: volume, muted: muted);
    }

    /// <summary>One value inside the open bracket. The frame itself is level 2; the running totals feed the summary.</summary>
    [Conditional("AURIS_DEV_TOOLS")]
    public void BracketSample(string @event, double? volume, bool? muted)
    {
        if (Level == TraceLevel.Off)
        {
            return;
        }

        if (_open is { } open)
        {
            _open = open with
            {
                LastTs = timeProvider.GetUtcNow(),
                FrameCount = open.FrameCount + 1,
                ToVolume = volume ?? open.ToVolume,
                ToMuted = muted ?? open.ToMuted,
            };
        }

        Frame(TraceOrigin.Pod, @event, volume: volume, muted: muted);
    }

    /// <summary>
    /// The bracket ended. <paramref name="outcome"/> distinguishes a real ChangeEnd from the sliding timeout expiring
    /// without one, which §20.2 keeps precisely because collapsing them would hide a Pod that stopped talking.
    ///
    /// With no bracket open, tracing was armed mid-gesture and the counters missed what had already gone by: a summary
    /// is still emitted, flagged <c>partial</c>, because §20.2's rule is that level 1 is never silent when something
    /// happened — a gesture that leaves no trace at all is worse than one known to be incomplete.
    /// </summary>
    [Conditional("AURIS_DEV_TOOLS")]
    public void BracketClose(BracketOutcome outcome, double? volume, bool? muted)
    {
        if (Level == TraceLevel.Off)
        {
            return;
        }

        var now = timeProvider.GetUtcNow();
        var open = _open ?? new OpenBracket(++_brackets, now, now, 0, null, null, volume, muted, Partial: true);
        _open = null;

        Emit(Level, PipeEventNames.TraceSummary, new TraceSummaryInfo(
            serial,
            ++_seq,
            now,
            open.Id,
            TraceOrigin.Pod,
            "change",
            outcome,
            null,
            open.FromVolume,
            volume ?? open.ToVolume,
            open.FromMuted,
            muted ?? open.ToMuted,
            open.FirstTs,
            open.LastTs,
            open.FrameCount,
            open.Partial));
    }

    /// <summary>Drops an open bracket without a summary — used when the pair itself is going away.</summary>
    [Conditional("AURIS_DEV_TOOLS")]
    public void AbandonBracket() => _open = null;

    private void Emit(TraceLevel level, string eventName, object data) => broadcaster.BroadcastTrace(serial, level, eventName, data);

    private readonly record struct OpenBracket(
        long Id,
        DateTimeOffset FirstTs,
        DateTimeOffset LastTs,
        int FrameCount,
        double? FromVolume,
        bool? FromMuted,
        double? ToVolume,
        bool? ToMuted,
        bool Partial);
}
