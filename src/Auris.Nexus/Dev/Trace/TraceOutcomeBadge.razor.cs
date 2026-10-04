#if AURIS_DEV_TOOLS
using Auris.Contracts.Pipe;
using Auris.Nexus.Trace;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components.Trace;

public partial class TraceOutcomeBadge
{
    [Parameter, EditorRequired] public TraceEntry Entry { get; set; } = default!;

    /// <summary>
    /// A summary with no bracket: an atomic occurrence (a command, a forced resync, a suspension — docs/service/20-trace-stream.md §20.2),
    /// delivered on the summary channel at semantic level. It has no gesture behind it, so "completed · 1 ticks ·
    /// 0 ms" described something that never happened; it renders flat, badged only when its outcome is not the
    /// ordinary one.
    /// </summary>
    internal static bool IsAtomic(TraceEntry entry) => entry.Summary is { Bracket: null };

    private static string OutcomeClass(BracketOutcome outcome) => outcome switch
    {
        BracketOutcome.Completed => "completed",
        BracketOutcome.TimedOut => "timeout",
        _ => "discarded",
    };
}
#endif
