using Auris.Contracts.Pipe;

namespace Auris.Nexus.Client;

/// <summary>
/// One full re-read of Service's state: exactly what docs/nexus/03-lifecycle.md §3.3 step 4 describes at startup and
/// docs/nexus/04-communication.md §4 requires again after every reconnect — <c>list-pods</c>/<c>list-audio</c>, then <c>pair-status</c> for every
/// Pod that came back paired, because <c>pair-changed</c> only ever reports the *next* change, <c>health</c>'s
/// discovery sources, which <c>source-health-changed</c> then keeps current the same way, and the firmware updates still
/// running, which <c>firmware-update-changed</c> likewise only moves on from. This is what makes Service's decision not to
/// sequence-number its state events safe (docs/service/14-open-items.md §14).
/// </summary>
public sealed record NexusSnapshot(
    ServiceStatusInfo Status,
    IReadOnlyList<PodInfo> Pods,
    IReadOnlyList<AudioInfo> Audio,
    IReadOnlyList<PairStateInfo> Pairs,
    IReadOnlyList<DiscoverySourceInfo> Sources,
    IReadOnlyList<FirmwareUpdateInfo> FirmwareUpdates);
