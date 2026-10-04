using System.Collections.Concurrent;
using Auris.Contracts.Pipe;

namespace Auris.Service.Diagnostics;

/// <summary>
/// Who is tracing what, and at which level (docs/service/20-trace-stream.md §20.4).
///
/// Subscriptions live here, keyed by session and serial, rather than on the AurisPair instance — pairs are destroyed
/// and rebuilt by <c>pair</c>/<c>unpair</c>/<c>forget</c>, and a subscription held on the instance would go dark
/// across a re-pair, which is exactly when docs/service/03-macro-architecture.md §3.15's residue swallowing is worth watching. For the same reason a
/// subscription for a Pod that is not paired yet is accepted and simply starts producing once the pair exists.
///
/// Several sessions may trace the same pair at once. Production is driven by the *maximum* level anyone asks for,
/// while delivery is filtered per session, so a terminal watching at <c>semantic</c> is never handed raw frames
/// because another terminal asked for them.
/// </summary>
public sealed class TraceSubscriptions
{
    /// <summary>Stands in for a serial in <c>trace --all</c>: every pair, including ones created later.</summary>
    public const string AllPairs = "*";

    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, TraceLevel>> _bySession = new();

    /// <summary>Raised when the effective level of anything may have changed, so the pairs can be re-told.</summary>
    public event Action? Changed;

    public bool Any => !_bySession.IsEmpty;

    public TraceLevel Set(Guid sessionId, string target, TraceLevel level)
    {
        var targets = _bySession.GetOrAdd(sessionId, static _ => new ConcurrentDictionary<string, TraceLevel>(StringComparer.Ordinal));
        if (level == TraceLevel.Off)
        {
            // Off for --all clears the session entirely: a per-serial subscription left behind would quietly keep
            // producing after someone believed they had turned tracing off.
            if (target == AllPairs)
            {
                targets.Clear();
            }
            else
            {
                targets.TryRemove(target, out _);
            }

            if (targets.IsEmpty)
            {
                _bySession.TryRemove(sessionId, out _);
            }
        }
        else
        {
            targets[target] = level;
        }

        Changed?.Invoke();
        return level;
    }

    /// <summary>A session disconnected — including abruptly, which is the case that would otherwise leak (docs/service/20-trace-stream.md §20.4).</summary>
    public void RemoveSession(Guid sessionId)
    {
        if (_bySession.TryRemove(sessionId, out _))
        {
            Changed?.Invoke();
        }
    }

    /// <summary>What this pair must produce: the highest level any session asks of it, directly or through --all.</summary>
    public TraceLevel EffectiveLevel(string serial)
    {
        var effective = TraceLevel.Off;
        foreach (var targets in _bySession.Values)
        {
            var level = LevelFor(targets, serial);
            if (level > effective)
            {
                effective = level;
            }
        }

        return effective;
    }

    /// <summary>Whether one session asked for an event of this level, for this pair — the per-session delivery filter.</summary>
    public bool ShouldReceive(Guid sessionId, string serial, TraceLevel level) =>
        _bySession.TryGetValue(sessionId, out var targets) && LevelFor(targets, serial) >= level;

    public IReadOnlyList<string> TracedPairs(Guid sessionId) =>
        _bySession.TryGetValue(sessionId, out var targets)
            ? targets.Keys.Order(StringComparer.Ordinal).ToArray()
            : [];

    /// <summary>An explicit serial wins over --all, so one pair can be watched in detail while the rest stay at summary level.</summary>
    private static TraceLevel LevelFor(ConcurrentDictionary<string, TraceLevel> targets, string serial) =>
        targets.TryGetValue(serial, out var exact) ? exact
        : targets.TryGetValue(AllPairs, out var all) ? all
        : TraceLevel.Off;
}
