#if AURIS_DEV_TOOLS
using Auris.Contracts.Pipe;
using Auris.Nexus.State;
using Auris.Nexus.Trace;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components.Trace;

public partial class TraceEntryLine
{
    [Inject] private NexusState State { get; set; } = default!;

    [Parameter, EditorRequired] public TraceEntry Entry { get; set; } = default!;

    /// <summary>Right-docked or undocked: the stacked, wrapping layout.</summary>
    [Parameter] public bool Narrow { get; set; }

    private string MsgClass => Narrow ? "t-msg-r" : "t-msg";

    private bool IsDiscarded => Entry.Summary is { Outcome: BracketOutcome.Discarded };

    private string LineClass(bool indent, bool frame) =>
        string.Join(' ', new[]
        {
            Narrow ? "t-line-r" : "t-line",
            indent ? "indent" : null,
            frame ? "frame" : null,
        }.Where(c => c is not null));

    internal static string Time(DateTimeOffset ts) => ts.LocalDateTime.ToString("HH:mm:ss.fff");

    /// <summary>Serials are unreadable at a glance; the Pod's name is what the reader is thinking in.</summary>
    private string PodName(string serial) =>
        State.FindPod(serial) is { } pod ? Display.PodName(pod) : serial;

    private static string FrameText(TraceFrameInfo frame)
    {
        var text = $"{frame.Origin.ToString().ToLowerInvariant()} · {frame.Event}";

        if (frame.Volume is { } volume)
        {
            text += $" {Math.Round(volume * 100)}%";
        }

        if (frame.Muted is { } muted)
        {
            text += muted ? " muted" : " unmuted";
        }

        return frame.Detail is { } detail ? $"{text} — {detail}" : text;
    }

    private string GroupText
    {
        get
        {
            if (Entry.Summary is not { } summary)
            {
                return Entry.Frames.Count > 0 ? FrameText(Entry.Frames[0]) : "…";
            }

            var text = summary.Event;

            // A summary carries both transitions, and a mute tap leaves the volume where it was: describe what the
            // bracket actually did. Preferring volume unconditionally turned every mute tap into "100% → 100%".
            var volumeMoved = summary.FromVolume is { } from && summary.ToVolume is { } to
                && Math.Round(from * 100) != Math.Round(to * 100);
            var muteDescribed = summary.FromMuted is not null && summary.ToMuted is not null;

            if (volumeMoved || (!muteDescribed && summary.FromVolume is not null && summary.ToVolume is not null))
            {
                // Both are non-null on this branch: checked by the pattern above or by the condition beside it.
                text += $" {Math.Round(summary.FromVolume!.Value * 100)}% → {Math.Round(summary.ToVolume!.Value * 100)}%";
            }
            else if (muteDescribed)
            {
                // Both non-null: that is what muteDescribed means.
                text += $" mute {(summary.FromMuted!.Value ? "on" : "off")} → {(summary.ToMuted!.Value ? "on" : "off")}";
            }

            return summary.Detail is { } detail ? $"{text} — {detail}" : text;
        }
    }

    /// <summary>
    /// The span a summary covers, and — when fewer frames arrived than it counted — the "12 of 15 shown" docs/nexus/07-release-variants.md §7.3
    /// asks for, so a partial bracket is never presented as a complete one.
    /// </summary>
    private string? Meta
    {
        get
        {
            if (Entry.Summary is not { } summary || TraceOutcomeBadge.IsAtomic(Entry))
            {
                return null;
            }

            if (Entry.IsUnderReported)
            {
                return T["Trace_ShownOf", Entry.Frames.Count, summary.FrameCount].Value;
            }

            if (summary.Outcome == BracketOutcome.TimedOut)
            {
                return T["Trace_NoChangeEnd"].Value;
            }

            var millis = (int)(summary.LastTs - summary.FirstTs).TotalMilliseconds;
            return summary.FrameCount > 0 ? T["Trace_TicksAndMillis", summary.FrameCount, millis].Value : null;
        }
    }
}
#endif
