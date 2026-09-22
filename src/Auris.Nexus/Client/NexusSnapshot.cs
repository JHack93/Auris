using Auris.Contracts.Pipe;

namespace Auris.Nexus.Client;

/// <summary>
/// One full re-read of Service's state: exactly what src/Auris.Nexus/CLAUDE.md §3.3 step 4 describes at startup and
/// §4 requires again after every reconnect — <c>list-pods</c>/<c>list-audio</c>, then <c>pair-status</c> for every
/// Pod that came back paired, because <c>pair-changed</c> only ever reports the *next* change. This is what makes
/// Service's decision not to sequence-number its state events safe (src/Auris.Service/CLAUDE.md §14).
/// </summary>
public sealed record NexusSnapshot(
    ServiceStatusInfo Status,
    IReadOnlyList<PodInfo> Pods,
    IReadOnlyList<AudioInfo> Audio,
    IReadOnlyList<PairStateInfo> Pairs);
