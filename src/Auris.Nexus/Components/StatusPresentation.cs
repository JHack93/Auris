using Auris.Contracts.Pipe;
using Auris.Nexus.Components.Icons;

namespace Auris.Nexus.Components;

/// <summary>
/// The one mapping from a Service-owned status to how it looks and reads. Every screen that shows a Pod or a card
/// goes through here, which is what stops the Dashboard and the Pods list from quietly disagreeing about what
/// colour "orphaned" is — and it keeps the docs/nexus/08-theming.md §8.5 rule enforceable in one place: the same status yields an icon for
/// somewhere tight and a word for somewhere with room, never two independently-chosen presentations.
/// </summary>
public static class StatusPresentation
{
    public static StatusLook For(PodStatus status) => status switch
    {
        PodStatus.Paired => new StatusLook(IconName.StatusOk, "tone-success", "PodStatus_Paired"),
        PodStatus.PairedAudioUnavailable => new StatusLook(IconName.CardUnavailable, "tone-warning", "PodStatus_PairedAudioUnavailable"),
        PodStatus.Orphaned => new StatusLook(IconName.StatusIdle, "tone-neutral", "PodStatus_Orphaned"),
        PodStatus.Incompatible => new StatusLook(IconName.Warning, "tone-danger", "PodStatus_Incompatible"),
        PodStatus.Warning => new StatusLook(IconName.Warning, "tone-warning", "PodStatus_Warning"),
        PodStatus.Handshaking => new StatusLook(IconName.Handshaking, "tone-info", "PodStatus_Handshaking"),
        PodStatus.Disconnected => new StatusLook(IconName.Offline, "tone-faint", "PodStatus_Disconnected"),

        // A firmware update (docs/nexus/11-updates.md §11): the Pod leaves USB on purpose, so none of these may read as disconnected.
        PodStatus.WaitingForLoader => new StatusLook(IconName.Warning, "tone-warning", "PodStatus_WaitingForLoader"),
        PodStatus.Updating => new StatusLook(IconName.FirmwareUpdating, "tone-info", "PodStatus_Updating"),
        PodStatus.InLoader => new StatusLook(IconName.InLoader, "tone-warning", "PodStatus_InLoader"),
        _ => new StatusLook(IconName.StatusIdle, "tone-neutral", "PodStatus_Orphaned"),
    };

    /// <summary>A Pod a firmware update is running on, or sitting in its loader: neither present as an Auris device nor gone.</summary>
    public static bool IsInFirmwareUpdate(PodStatus status) =>
        status is PodStatus.WaitingForLoader or PodStatus.Updating or PodStatus.InLoader;

    /// <summary>
    /// A card's status as the user thinks of it — plugged in or not, paired or not (backlog J12) — built from
    /// <see cref="AudioInfo.Present"/> and <see cref="AudioInfo.PairedSerials"/>. Service's own
    /// <see cref="AudioStatus"/> (Idle/Active: whether it is driving the card right now) is internal and never shown.
    /// A disconnected card says only that: where it matters, its pairing is shown by the row itself.
    /// </summary>
    public static StatusLook For(AudioInfo card) =>
        !card.Present ? new StatusLook(IconName.Offline, "tone-faint", "AudioStatus_Disconnected")
        : card.PairedSerials.Count > 0 ? new StatusLook(IconName.StatusOk, "tone-success", "AudioStatus_Paired")
        : new StatusLook(IconName.StatusIdle, "tone-neutral", "AudioStatus_Connected");

    /// <summary>
    /// docs/nexus/05-screens.md §5.1: the tooltip is <see cref="PodInfo.StatusDetail"/> when Service supplied one — the actual reason behind
    /// a warning, an incompatible firmware or a stalled handshake — and otherwise the bare status word, for the
    /// states that explain themselves and carry no detail.
    /// </summary>
    public static string Tooltip(PodInfo pod, string statusWord) =>
        string.IsNullOrWhiteSpace(pod.StatusDetail) ? statusWord : pod.StatusDetail;

    /// <summary>A Pod that is not physically here: its card and rows render dimmed rather than differently shaped.</summary>
    public static bool IsAbsent(PodStatus status) => status == PodStatus.Disconnected;

    public static bool IsAbsent(AudioStatus status) => status == AudioStatus.Disconnected;
}

/// <summary>How one status is drawn: which icon, which tone class from app.css, and which resource key for the word.</summary>
public readonly record struct StatusLook(IconName Icon, string Tone, string LabelKey);
