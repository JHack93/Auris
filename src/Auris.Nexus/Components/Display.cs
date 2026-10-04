using Auris.Contracts.Pipe;

namespace Auris.Nexus.Components;

/// <summary>
/// Naming, in one place. Both entities Nexus shows carry several names and a fallback order, and getting that
/// order wrong is the kind of thing that only shows up on someone else's hardware — a Pod with no saved name
/// rendering as an empty string, a card rendering as its raw adapter string on one screen and its friendly name on
/// another. So the order is written once here and every screen uses it.
/// </summary>
public static class Display
{
    /// <summary>The name an unnamed Pod goes by — the same default its own screen shows (docs/service/16-pod-protocol.md §16.7).</summary>
    public const string DefaultPodName = "Auris Pod";

    /// <summary>
    /// A Pod's name, falling back to <see cref="DefaultPodName"/> (backlog J1). Service treats a blank name as
    /// cleared (the rename field says so), so whitespace is checked rather than null alone. Several Pods may share a
    /// name: it is only ever displayed, never used to find a Pod — the serial is the identity.
    /// </summary>
    public static string PodName(PodInfo pod) =>
        string.IsNullOrWhiteSpace(pod.Name) ? DefaultPodName : pod.Name;

    /// <summary>
    /// A card's name: the one saved in Auris if there is one, otherwise Windows' own composed name. The narrower
    /// halves (<c>EndpointName</c>, <c>AdapterName</c>) are identity detail for the card's own page (docs/nexus/05-screens.md §5.6), not a
    /// display name — <c>FriendlyName</c> is the one Windows itself would show.
    /// </summary>
    public static string AudioName(AudioInfo audio) =>
        string.IsNullOrWhiteSpace(audio.Name) ? audio.FriendlyName : audio.Name;

    /// <summary>The name a Pod's paired card should be called, or null when it has none.</summary>
    public static string? PairedCardName(PodInfo pod, Func<string, AudioInfo?> lookup) =>
        pod.PairedAudioId is { } id && lookup(id) is { } audio ? AudioName(audio) : null;
}
