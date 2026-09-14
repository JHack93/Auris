using Auris.Service.Audio;
using Auris.Service.Hosting;
using Auris.Service.Orchestration;
using Auris.Service.Pods;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Discovery;

/// <summary>
/// USB Watcher role (src/Auris.Service/CLAUDE.md §3.2), generalized over every registered
/// <see cref="IPodDiscoverySource"/> (§9). Pure discovery: Watcher → Orchestrator, nothing else.
/// </summary>
public sealed class PodWatcher(
    IEnumerable<IPodDiscoverySource> sources,
    IOrchestratorInbox inbox,
    BootstrapCoordinator bootstrap,
    IShutdownCheckpoint checkpoint,
    ILogger<PodWatcher> logger) : BackgroundService, IPodDiscoverySink
{
    public void OnPodArrived(string serial, IPodTransport transport)
    {
        if (!inbox.Post(new PodArrived(serial, transport)))
        {
            _ = transport.DisposeAsync().AsTask();
        }
    }

    public void OnPodDeparted(string serial, IPodTransport transport) => inbox.Post(new PodDeparted(serial, transport));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.WhenAll(sources.Select(source => StartSourceAsync(source, stoppingToken)));
        }
        finally
        {
            // A failed source must never hold bootstrap hostage.
            bootstrap.MarkPodDiscoveryEnumerated();
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        checkpoint.Report(ShutdownPhaseHints.DiscoveryWatcherStop);
        await base.StopAsync(cancellationToken);
        foreach (var source in sources)
        {
            await source.StopAsync(cancellationToken);
        }
    }

    private async Task StartSourceAsync(IPodDiscoverySource source, CancellationToken ct)
    {
        try
        {
            await source.StartAsync(this, ct);
            logger.LogInformation("Pod discovery source '{Source}' started", source.Name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Pod discovery source '{Source}' failed to start", source.Name);
        }
    }
}

/// <summary>Audio Watcher role (§3.3): system-wide endpoint presence only.</summary>
public sealed class AudioWatcher(
    IEnumerable<IAudioDiscoverySource> sources,
    IOrchestratorInbox inbox,
    BootstrapCoordinator bootstrap,
    IShutdownCheckpoint checkpoint,
    ILogger<AudioWatcher> logger) : BackgroundService, IAudioDiscoverySink
{
    public void OnEndpointArrived(AudioEndpointInfo endpoint) => inbox.Post(new AudioEndpointArrived(endpoint));

    public void OnEndpointDeparted(string endpointId) => inbox.Post(new AudioEndpointDeparted(endpointId));
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.WhenAll(sources.Select(source => StartSourceAsync(source, stoppingToken)));
        }
        finally
        {
            bootstrap.MarkAudioDiscoveryEnumerated();
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        checkpoint.Report(ShutdownPhaseHints.DiscoveryWatcherStop);
        await base.StopAsync(cancellationToken);
        foreach (var source in sources)
        {
            await source.StopAsync(cancellationToken);
        }
    }

    private async Task StartSourceAsync(IAudioDiscoverySource source, CancellationToken ct)
    {
        try
        {
            await source.StartAsync(this, ct);
            logger.LogInformation("Audio discovery source '{Source}' started", source.Name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Audio discovery source '{Source}' failed to start", source.Name);
        }
    }
}
