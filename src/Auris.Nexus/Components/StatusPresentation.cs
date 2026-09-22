using Auris.Contracts.Pipe;

namespace Auris.Nexus.Components;

/// <summary>
/// The one mapping from a Service-owned status to how it looks and reads. Every screen that shows a Pod or a card
/// goes through here, which is what stops the Dashboard and the Pods list from quietly disagreeing about what
/// colour "orphaned" is — and it keeps the §8.5 rule enforceable in one place: the same status yields an icon for
/// somewhere tight and a word for somewhere with room, never two independently-chosen presentations.
/// </summary>
public static class StatusPresentation
{
    public static StatusLook For(PodStatus status) => status switch
    {
        PodStatus.Paired => new StatusLook("check", "tone-success", "PodStatus_Paired", 3),
        PodStatus.PairedAudioUnavailable => new StatusLook("offline", "tone-warning", "PodStatus_PairedAudioUnavailable", 2.4),
        PodStatus.Orphaned => new StatusLook("dash", "tone-neutral", "PodStatus_Orphaned", 3),
        PodStatus.Incompatible => new StatusLook("warning", "tone-danger", "PodStatus_Incompatible", 2.4),
        PodStatus.Warning => new StatusLook("warning", "tone-warning", "PodStatus_Warning", 2.4),
        PodStatus.Handshaking => new StatusLook("handshake", "tone-accent", "PodStatus_Handshaking", 2.2),
        PodStatus.Disconnected => new StatusLook("offline", "tone-faint", "PodStatus_Disconnected", 2.2),
        _ => new StatusLook("dash", "tone-neutral", "PodStatus_Orphaned", 3),
    };

    public static StatusLook For(AudioStatus status) => status switch
    {
        AudioStatus.Active => new StatusLook("check", "tone-success", "AudioStatus_Active", 3),
        AudioStatus.Idle => new StatusLook("dash", "tone-neutral", "AudioStatus_Idle", 3),
        AudioStatus.Disconnected => new StatusLook("offline", "tone-faint", "AudioStatus_Disconnected", 2.2),
        _ => new StatusLook("dash", "tone-neutral", "AudioStatus_Idle", 3),
    };

    /// <summary>
    /// §5.1: the tooltip is <see cref="PodInfo.StatusDetail"/> when Service supplied one — the actual reason behind
    /// a warning, an incompatible firmware or a stalled handshake — and otherwise the bare status word, for the
    /// states that explain themselves and carry no detail.
    /// </summary>
    public static string Tooltip(PodInfo pod, string statusWord) =>
        string.IsNullOrWhiteSpace(pod.StatusDetail) ? statusWord : pod.StatusDetail;

    /// <summary>A Pod that is not physically here: its card and rows render dimmed rather than differently shaped.</summary>
    public static bool IsAbsent(PodStatus status) => status == PodStatus.Disconnected;

    public static bool IsAbsent(AudioStatus status) => status == AudioStatus.Disconnected;
}

/// <summary>
/// How one status is drawn: which glyph, which tone class from app.css, which resource key for the word, and the
/// stroke weight that glyph needs to read correctly at badge size.
/// </summary>
public readonly record struct StatusLook(string Icon, string Tone, string LabelKey, double StrokeWidth);
