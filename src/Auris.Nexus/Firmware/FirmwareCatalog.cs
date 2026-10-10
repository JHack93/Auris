using Auris.Contracts.Pipe;
using Auris.Nexus.Updates;
using PodBuildType = Auris.Contracts.Protocol.PodBuildType;
using PodBuildTypes = Auris.Contracts.Protocol.PodBuildTypes;

namespace Auris.Nexus.Firmware;

/// <summary>
/// The Pod firmware available to this Nexus (docs/nexus/11-updates.md §11): the latest Pod release of each Pod's channel,
/// and which Pods it is offered to. A view over <see cref="UpdateChecker"/>, which reads every kind of release at once
/// and decides when to ask GitHub — at startup and when a Pod connects, within the user's check interval, never on a
/// timer (root CLAUDE.md §4.1).
///
/// The channel follows the Pod (docs/root/05-interoperability.md §5.7): a Dev-Release Nexus keeps the build the Pod runs, a normal one
/// offers normal firmware only — so updating a Dev-Release Pod from it switches the Pod to normal firmware, which the
/// Firmware tab says (<see cref="LeavesDevBuild"/>). Switching on purpose is Create Pod's.
///
/// No protocol-version matching: PC and Pod releases are not coupled, and compatibility comes from keeping both up to
/// date (docs/root/05-interoperability.md §5.7).
/// </summary>
public sealed class FirmwareCatalog : IDisposable
{
    private readonly UpdateChecker _updates;

    public FirmwareCatalog(UpdateChecker updates)
    {
        _updates = updates;
        _updates.Changed += OnChanged;
    }

    public event Action? Changed;

    public UpdateCheckState CheckState => _updates.State;

    public string? Error => _updates.Error;

    /// <summary>Whether this Nexus offers Dev-Release firmware at all: a Dev-Release Nexus.</summary>
    public bool HasDevChannel => _updates.DevChannel;

    /// <summary>The latest release known for <paramref name="pod"/> — this run's or the cache's — for showing what is available.</summary>
    public PodRelease? LatestFor(PodInfo? pod) => _updates.KnownLatestPodFor(pod);

    /// <summary>The versions a Pod can be created with in one channel, newest first (docs/root/05-interoperability.md §5.8).</summary>
    public IReadOnlyList<PodRelease> Creatable(bool devChannel) => _updates.KnownCreatablePods(devChannel);

    /// <summary>
    /// The release to offer this Pod, or null: the latest of its channel, when it is newer than the firmware the Pod last
    /// reported — in its loader or not. Only once the release was confirmed online this run (or the check failed and the
    /// cache is all there is). What notifications offer (docs/nexus/11-updates.md §11).
    /// </summary>
    public PodRelease? OfferFor(PodInfo pod) =>
        _updates.LatestPodFor(pod) is { } latest && FirmwareVersion.TryParse(pod.FirmwareVersion, out var running) && latest.Version > running
            ? latest
            : null;

    /// <summary>
    /// The release a Pod in its loader can be reinstalled with, whatever it last reported: nothing on it is running, and
    /// after an interrupted write the version it reported may not be what its flash holds
    /// (docs/service/23-pod-firmware-update.md §23.4). Offered on its Firmware tab only — never as a notification: a Pod in
    /// its loader is there on purpose far more often than it is stuck (decided 2026-10-07).
    /// </summary>
    public PodRelease? RecoveryFor(PodInfo pod) => pod.Status == PodStatus.InLoader ? _updates.LatestPodFor(pod) : null;

    /// <summary>
    /// Installing what this Nexus offers would take <paramref name="pod"/> off Dev-Release firmware: a normal Nexus, a Pod that
    /// last reported a developer build (docs/root/05-interoperability.md §5.7).
    /// </summary>
    public bool LeavesDevBuild(PodInfo pod) => !_updates.DevChannel && PodBuildTypes.HasDevTools(pod.BuildType ?? PodBuildType.Release);

    /// <summary>Whether what this Nexus offers <paramref name="pod"/> — <see cref="LatestFor"/>, <see cref="OfferFor"/> — is the developer build.</summary>
    public bool OffersDevBuild(PodInfo pod) => _updates.DevChannelFor(pod);

    /// <summary>Looks the releases up again, whatever the check interval.</summary>
    public Task CheckAsync() => _updates.CheckNowAsync();

    private void OnChanged() => Changed?.Invoke();

    public void Dispose() => _updates.Changed -= OnChanged;
}
