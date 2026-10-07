using Auris.Contracts.Pipe;
using Auris.Nexus.Updates;

namespace Auris.Nexus.Firmware;

/// <summary>
/// The Pod firmware available to this Nexus (docs/nexus/11-updates.md §11): the latest Pod release of its own channel,
/// and which Pods it is offered to. A view over <see cref="UpdateChecker"/>, which reads every kind of release at once
/// and decides when to ask GitHub — at startup and when a Pod connects, within the user's check interval, never on a
/// timer (root CLAUDE.md §4.1).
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

    /// <summary>The latest release known — this run's or the cache's — for showing what is available.</summary>
    public PodRelease? Latest => _updates.KnownLatestPod;

    public string? Error => _updates.Error;

    /// <summary>The versions a Pod can be created with, newest first (docs/root/05-interoperability.md §5.8).</summary>
    public IReadOnlyList<PodRelease> Creatable => _updates.KnownCreatablePods;

    /// <summary>
    /// The release to offer this Pod, or null: the latest, when it is newer than the firmware the Pod last reported —
    /// in its loader or not. Only once the release was confirmed online this run (or the check failed and the cache is
    /// all there is). What notifications offer (docs/nexus/11-updates.md §11).
    /// </summary>
    public PodRelease? OfferFor(PodInfo pod) =>
        _updates.LatestPod is { } latest && FirmwareVersion.TryParse(pod.FirmwareVersion, out var running) && latest.Version > running
            ? latest
            : null;

    /// <summary>
    /// The release a Pod in its loader can be reinstalled with, whatever it last reported: nothing on it is running, and
    /// after an interrupted write the version it reported may not be what its flash holds
    /// (docs/service/23-pod-firmware-update.md §23.4). Offered on its Firmware tab only — never as a notification: a Pod in
    /// its loader is there on purpose far more often than it is stuck (decided 2026-10-07).
    /// </summary>
    public PodRelease? RecoveryFor(PodInfo pod) => pod.Status == PodStatus.InLoader ? _updates.LatestPod : null;

    /// <summary>Looks the releases up again, whatever the check interval.</summary>
    public Task CheckAsync() => _updates.CheckNowAsync();

    private void OnChanged() => Changed?.Invoke();

    public void Dispose() => _updates.Changed -= OnChanged;
}
