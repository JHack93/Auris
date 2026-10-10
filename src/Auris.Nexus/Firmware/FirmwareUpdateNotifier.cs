using Auris.Contracts.Pipe;
using Auris.Nexus.Components;
using Auris.Nexus.State;

namespace Auris.Nexus.Firmware;

/// <summary>
/// "Firmware X is available for &lt;Pod&gt;" (docs/nexus/11-updates.md §11, docs/nexus/05-screens.md §5.9): a condition per Pod that has a newer
/// release offered, with Update as its action, resolving by itself once the Pod runs that version. There is no
/// Dashboard badge: this and the Firmware tab are where an update is offered.
///
/// It re-reads the mirror and the catalog on every change, like <see cref="SourceHealthNotifier"/>, and the center's
/// de-duplication makes the re-assert free. The condition carries the Pod's <see cref="FirmwareProgress"/> operation, so
/// once an update starts — from here, the panel or the Firmware tab — it shows the progress in place of Update. A Pod
/// mid-update is otherwise left alone, so a condition neither resolves nor re-raises half way through; one that is
/// forgotten is withdrawn rather than resolved.
/// </summary>
public sealed class FirmwareUpdateNotifier : IDisposable
{
    private const string KeyPrefix = "firmware/";

    private readonly NexusState _state;
    private readonly FirmwareCatalog _catalog;
    private readonly FirmwareUpdateCoordinator _coordinator;
    private readonly NotificationCenter _notifications;
    private readonly PodCreationBoards _creating;
    private readonly FirmwareProgress _progress;

    public FirmwareUpdateNotifier(
        NexusState state,
        FirmwareCatalog catalog,
        FirmwareUpdateCoordinator coordinator,
        NotificationCenter notifications,
        PodCreationBoards creating,
        FirmwareProgress progress)
    {
        _state = state;
        _catalog = catalog;
        _coordinator = coordinator;
        _notifications = notifications;
        _creating = creating;
        _progress = progress;

        _state.Changed += Evaluate;
        _catalog.Changed += Evaluate;
        _creating.Changed += Evaluate;
        Evaluate();
    }

    private void Evaluate()
    {
        var pods = _state.Pods;
        foreach (var pod in pods)
        {
            if (pod.Status is PodStatus.WaitingForLoader or PodStatus.Updating)
            {
                continue;
            }

            var key = KeyPrefix + pod.Serial;
            if (_creating.Contains(pod.Serial))
            {
                // In its loader to be erased by Create Pod, not stuck there: nothing to offer, and an offer already up goes.
                _notifications.Withdraw(key);
                continue;
            }

            var name = Display.PodName(pod);
            if (_catalog.OfferFor(pod) is { } offer)
            {
                var version = offer.Version.ToString();
                var serial = pod.Serial;
                _notifications.RaiseCondition(
                    key,
                    NotificationTone.Info,
                    new NotificationText("Notify_FirmwareAvailable", version, name),
                    new NotificationText("Notify_FirmwareInstalled", version, name),
                    action: new NotificationAction(new NotificationText("Notify_UpdateFirmware"), () => _coordinator.UpdateAsync(serial)),
                    operation: _progress.For(serial));
            }
            else if (_catalog.LatestFor(pod) is { } latest
                && FirmwareVersion.TryParse(pod.FirmwareVersion, out var running)
                && running >= latest.Version)
            {
                _notifications.Resolve(key);
            }
        }

        foreach (var active in _notifications.Active)
        {
            if (active.ConditionKey is { } key
                && key.StartsWith(KeyPrefix, StringComparison.Ordinal)
                && !pods.Any(p => p.Serial.Equals(key[KeyPrefix.Length..], StringComparison.OrdinalIgnoreCase)))
            {
                _notifications.Withdraw(key);
            }
        }
    }

    public void Dispose()
    {
        _state.Changed -= Evaluate;
        _catalog.Changed -= Evaluate;
        _creating.Changed -= Evaluate;
    }
}
