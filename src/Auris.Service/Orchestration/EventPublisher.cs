using Auris.Contracts.Pipe;
using Auris.Service.Persistence;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Orchestration;

/// <summary>Fan-out of state-change events to connected clients (implemented by UI Pipe Registry).</summary>
public interface IEventBroadcaster
{
    void Broadcast(string eventName, object? data);

    /// <summary>To one connection only, for an event that concerns no other client (docs/root/05-interoperability.md §5.8).</summary>
    void SendTo(Guid clientId, string eventName, object? data);
}

/// <summary>
/// Decides what a state change means for the outside world: which event to broadcast, and whether the
/// persisted state must be saved (docs/service/03-macro-architecture.md §3.1). Orchestrator-thread only.
/// </summary>
public sealed class EventPublisher(DeviceRegistry registry, IPersistenceManager persistence, IEventBroadcaster broadcaster, ILogger<EventPublisher> logger)
{
    /// <summary>
    /// The last <c>pod-changed</c> snapshot pushed for each Pod. Many independent paths announce a Pod (a session
    /// report, an arrival, a pair's state, a command), and two of them regularly describe the same state: the push is
    /// skipped when it would repeat the previous one word for word (docs/service/22-first-real-pod-run.md §22.2, finding 3). Nothing is lost by it — every
    /// payload is a full snapshot (docs/service/05-command-surface.md §5) and a client that connects later reads the current state in full anyway.
    /// </summary>
    private readonly Dictionary<string, PodInfo> _lastPodPushed = new(StringComparer.Ordinal);

    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        if (!registry.IsDirty)
        {
            return;
        }

        await persistence.SaveAsync(registry.ToPersistedState(), cancellationToken);
        registry.IsDirty = false;
    }

    public void PodChanged(PodEntry pod)
    {
        var info = registry.ToInfo(pod);
        if (_lastPodPushed.TryGetValue(info.Serial, out var last) && last == info)
        {
            return;
        }

        _lastPodPushed[info.Serial] = info;
        broadcaster.Broadcast(PipeEventNames.PodChanged, info);
    }

    public void AudioChanged(AudioEntry audio) => broadcaster.Broadcast(PipeEventNames.AudioChanged, registry.ToInfo(audio));

    public void PairChanged(PairStateInfo state) => broadcaster.Broadcast(PipeEventNames.PairChanged, state);

    public void PodRemoved(string serial)
    {
        _lastPodPushed.Remove(serial); // if the Pod comes back, its first snapshot is news again
        broadcaster.Broadcast(PipeEventNames.PodRemoved, new RemovedInfo(serial));
    }

    public void AudioRemoved(Guid audioId) => broadcaster.Broadcast(PipeEventNames.AudioRemoved, new RemovedInfo(audioId.ToString()));

    public void ServiceStatusChanged(ServiceStatusInfo status) => broadcaster.Broadcast(PipeEventNames.ServiceStatusChanged, status);

    public void ServiceStopping() => broadcaster.Broadcast(PipeEventNames.ServiceStopping, null);

    public void SettingChanged(SettingInfo setting) => broadcaster.Broadcast(PipeEventNames.SettingChanged, setting);

    public void SourceHealthChanged(DiscoverySourceInfo source) => broadcaster.Broadcast(PipeEventNames.SourceHealthChanged, source);

    public void RejectedDevicesChanged(IReadOnlyList<RejectedDeviceInfo> devices) => broadcaster.Broadcast(PipeEventNames.RejectedChanged, devices);

    public void FirmwareUpdateChanged(FirmwareUpdateInfo info) => broadcaster.Broadcast(PipeEventNames.FirmwareUpdateChanged, info);

    /// <summary>Only to the session's owner: a Nexus that was refused the lock has moved on and acts on none of it.</summary>
    public void PodDetectionChanged(Guid owner, PodDetectionInfo info) => broadcaster.SendTo(owner, PipeEventNames.PodDetectionChanged, info);

    /// <summary>Removes ephemeral absent entities and announces the removals.</summary>
    public void PruneAndAnnounce()
    {
        var (pods, audios) = registry.PruneEphemeral();
        foreach (var serial in pods)
        {
            logger.LogDebug("Forgot ephemeral Pod {Serial}", serial);
            PodRemoved(serial);
        }

        foreach (var audioId in audios)
        {
            AudioRemoved(audioId);
        }
    }
}
