using Auris.Contracts.Pipe;
using Auris.Service.Persistence;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Orchestration;

/// <summary>Fan-out of state-change events to connected clients (implemented by UI Pipe Registry).</summary>
public interface IEventBroadcaster
{
    void Broadcast(string eventName, object? data);
}

/// <summary>
/// Decides what a state change means for the outside world: which event to broadcast, and whether the
/// persisted state must be saved (src/Auris.Service/CLAUDE.md §3.1). Orchestrator-thread only.
/// </summary>
public sealed class EventPublisher(DeviceRegistry registry, IPersistenceManager persistence, IEventBroadcaster broadcaster, ILogger<EventPublisher> logger)
{
    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        if (!registry.IsDirty)
        {
            return;
        }

        await persistence.SaveAsync(registry.ToPersistedState(), cancellationToken);
        registry.IsDirty = false;
    }

    public void PodChanged(PodEntry pod) => broadcaster.Broadcast(PipeEventNames.PodChanged, registry.ToInfo(pod));

    public void AudioChanged(AudioEntry audio) => broadcaster.Broadcast(PipeEventNames.AudioChanged, registry.ToInfo(audio));

    public void PairChanged(PairStateInfo state) => broadcaster.Broadcast(PipeEventNames.PairChanged, state);

    public void PodRemoved(string serial) => broadcaster.Broadcast(PipeEventNames.PodRemoved, new RemovedInfo(serial));

    public void AudioRemoved(Guid audioId) => broadcaster.Broadcast(PipeEventNames.AudioRemoved, new RemovedInfo(audioId.ToString()));

    public void ServiceStatusChanged(ServiceStatusInfo status) => broadcaster.Broadcast(PipeEventNames.ServiceStatusChanged, status);

    public void ServiceStopping() => broadcaster.Broadcast(PipeEventNames.ServiceStopping, null);

    public void SettingChanged(SettingInfo setting) => broadcaster.Broadcast(PipeEventNames.SettingChanged, setting);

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
