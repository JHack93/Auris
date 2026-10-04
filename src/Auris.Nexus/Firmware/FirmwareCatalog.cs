using Auris.Contracts.Pipe;
using Auris.Nexus.Updates;

namespace Auris.Nexus.Firmware;

/// <summary>
/// The Pod firmware available to this Nexus (src/Auris.Nexus/CLAUDE.md §11): the latest Pod release of its own channel,
/// and which Pods it is offered to. A view over <see cref="UpdateChecker"/>, which reads every kind of release at once
/// and decides when to ask GitHub — at startup and when a Pod connects, within the user's check interval, never on a
/// timer (root CLAUDE.md §4.1).
///
/// No protocol-version matching: PC and Pod releases are not coupled, and compatibility comes from keeping both up to
/// date (root §5.7).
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

    public PodRelease? Latest => _updates.LatestPod;

    public string? Error => _updates.Error;

    /// <summary>
    /// The release to offer this Pod, or null. Offered when it is newer than the firmware the Pod reports; to a Pod
    /// sitting in its loader whatever it reports, since nothing on it is running (Service §23.4).
    /// </summary>
    public PodRelease? OfferFor(PodInfo pod)
    {
        var latest = Latest;
        if (latest is null)
        {
            return null;
        }

        if (pod.Status == PodStatus.InLoader)
        {
            return latest;
        }

        return FirmwareVersion.TryParse(pod.FirmwareVersion, out var running) && latest.Version > running ? latest : null;
    }

    /// <summary>Looks the releases up again, whatever the check interval.</summary>
    public Task CheckAsync() => _updates.CheckNowAsync();

    private void OnChanged() => Changed?.Invoke();

    public void Dispose() => _updates.Changed -= OnChanged;
}
