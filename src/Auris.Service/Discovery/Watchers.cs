using Auris.Contracts.Pipe;
using Auris.Service.Audio;
using Auris.Service.Diagnostics;
using Auris.Service.Hosting;
using Auris.Service.Orchestration;
using Auris.Service.Pods;
using Auris.Service.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Discovery;

/// <summary>
/// USB Watcher role (docs/service/03-macro-architecture.md §3.2), generalized over every registered
/// <see cref="IPodDiscoverySource"/> (docs/service/09-debug-bridge.md §9). Pure discovery: Watcher → Orchestrator, nothing else.
/// </summary>
public sealed class PodWatcher(
    IEnumerable<IPodDiscoverySource> sources,
    IOrchestratorInbox inbox,
    BootstrapCoordinator bootstrap,
    IShutdownCheckpoint checkpoint,
    ISettingsManager settings,
    ServiceDiagnostics diagnostics,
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

    public void OnSourceFailed(string source, string error)
    {
        logger.LogError("Pod discovery source '{Source}' stopped working: {Error}. A re-enumerate restarts it", source, error);
        inbox.Post(new SourceHealthChanged(diagnostics.SourceDied(DiscoverySourceKind.Pod, source, error)));
    }

    /// <summary>Refusals are recorded by the sources themselves; the Watcher only carries the change to the Orchestrator.</summary>
    private void OnRejectedDevicesChanged() => inbox.Post(new RejectedDevicesChanged(diagnostics.RejectedDevices()));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        diagnostics.RejectedDevicesChanged += OnRejectedDevicesChanged;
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
        checkpoint.Report(ShutdownPhaseHints.DiscoveryWatcherStop(settings.Current));
        diagnostics.RejectedDevicesChanged -= OnRejectedDevicesChanged;
        await base.StopAsync(cancellationToken);
        foreach (var source in sources)
        {
            await source.StopAsync(cancellationToken);
        }
    }

    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21: re-runs enumeration on every source, and retries <see cref="IPodDiscoverySource.StartAsync"/> on one that
    /// failed to start — which is the case this exists for. A source that failed is logged once and then never
    /// mentioned again, leaving the service "ready" with no Pod discovery at all and no cure short of a restart.
    /// </summary>
    public async Task<IReadOnlyList<ReenumerateResultInfo>> ReenumerateAsync(CancellationToken cancellationToken)
    {
        var results = new List<ReenumerateResultInfo>();
        foreach (var source in sources)
        {
            results.Add(await ReenumerateSourceAsync(source, cancellationToken));
        }

        return results;
    }

    private async Task<ReenumerateResultInfo> ReenumerateSourceAsync(IPodDiscoverySource source, CancellationToken ct)
    {
        const DiscoverySourceKind Kind = DiscoverySourceKind.Pod;
        try
        {
            if (diagnostics.Source(Kind, source.Name) is { State: not DiscoverySourceState.Running } recorded)
            {
                if (recorded.State == DiscoverySourceState.Died)
                {
                    await source.StopAsync(ct); // releases what the dead run still holds before starting over
                }

                await StartSourceAsync(source, ct); // records the outcome in diagnostics either way
                return diagnostics.Source(Kind, source.Name) is { State: DiscoverySourceState.Running }
                    ? new ReenumerateResultInfo(source.Name, Kind, ReenumerateOutcome.Restarted, null)
                    : new ReenumerateResultInfo(source.Name, Kind, ReenumerateOutcome.Failed, diagnostics.Source(Kind, source.Name)?.Error);
            }

            if (!source.CanReenumerate)
            {
                return new ReenumerateResultInfo(source.Name, Kind, ReenumerateOutcome.NotSupported, null);
            }

            await source.ReenumerateAsync(ct);
            return new ReenumerateResultInfo(source.Name, Kind, ReenumerateOutcome.Reenumerated, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Pod discovery source '{Source}' failed to re-enumerate", source.Name);
            return new ReenumerateResultInfo(source.Name, Kind, ReenumerateOutcome.Failed, ex.Message);
        }
    }

    private async Task StartSourceAsync(IPodDiscoverySource source, CancellationToken ct)
    {
        try
        {
            await source.StartAsync(this, ct);
            inbox.Post(new SourceHealthChanged(diagnostics.SourceStarted(DiscoverySourceKind.Pod, source.Name)));
            logger.LogInformation("Pod discovery source '{Source}' started", source.Name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // docs/service/21-pipe-surface-audit.md §21: a failed source must not hold bootstrap hostage, but the service then reaches "ready" without it —
            // recorded here so `health` can say so instead of the failure living only in the log file.
            inbox.Post(new SourceHealthChanged(diagnostics.SourceFailed(DiscoverySourceKind.Pod, source.Name, ex.Message)));
            logger.LogError(ex, "Pod discovery source '{Source}' failed to start", source.Name);
        }
    }
}

/// <summary>Audio Watcher role (docs/service/03-macro-architecture.md §3.3): system-wide endpoint presence only.</summary>
public sealed class AudioWatcher(
    IEnumerable<IAudioDiscoverySource> sources,
    IOrchestratorInbox inbox,
    BootstrapCoordinator bootstrap,
    IShutdownCheckpoint checkpoint,
    ISettingsManager settings,
    ServiceDiagnostics diagnostics,
    ILogger<AudioWatcher> logger) : BackgroundService, IAudioDiscoverySink
{
    public void OnEndpointArrived(AudioEndpointInfo endpoint) => inbox.Post(new AudioEndpointArrived(endpoint));

    public void OnEndpointDeparted(string endpointId) => inbox.Post(new AudioEndpointDeparted(endpointId));

    public void OnSourceFailed(string source, string error)
    {
        logger.LogError("Audio discovery source '{Source}' stopped working: {Error}. A re-enumerate restarts it", source, error);
        inbox.Post(new SourceHealthChanged(diagnostics.SourceDied(DiscoverySourceKind.Audio, source, error)));
    }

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
        checkpoint.Report(ShutdownPhaseHints.DiscoveryWatcherStop(settings.Current));
        await base.StopAsync(cancellationToken);
        foreach (var source in sources)
        {
            await source.StopAsync(cancellationToken);
        }
    }

    /// <summary>docs/service/21-pipe-surface-audit.md §21, mirroring <see cref="PodWatcher.ReenumerateAsync"/> for audio endpoints.</summary>
    public async Task<IReadOnlyList<ReenumerateResultInfo>> ReenumerateAsync(CancellationToken cancellationToken)
    {
        var results = new List<ReenumerateResultInfo>();
        foreach (var source in sources)
        {
            results.Add(await ReenumerateSourceAsync(source, cancellationToken));
        }

        return results;
    }

    private async Task<ReenumerateResultInfo> ReenumerateSourceAsync(IAudioDiscoverySource source, CancellationToken ct)
    {
        const DiscoverySourceKind Kind = DiscoverySourceKind.Audio;
        try
        {
            if (diagnostics.Source(Kind, source.Name) is { State: not DiscoverySourceState.Running } recorded)
            {
                if (recorded.State == DiscoverySourceState.Died)
                {
                    await source.StopAsync(ct);
                }

                await StartSourceAsync(source, ct);
                return diagnostics.Source(Kind, source.Name) is { State: DiscoverySourceState.Running }
                    ? new ReenumerateResultInfo(source.Name, Kind, ReenumerateOutcome.Restarted, null)
                    : new ReenumerateResultInfo(source.Name, Kind, ReenumerateOutcome.Failed, diagnostics.Source(Kind, source.Name)?.Error);
            }

            if (!source.CanReenumerate)
            {
                return new ReenumerateResultInfo(source.Name, Kind, ReenumerateOutcome.NotSupported, null);
            }

            await source.ReenumerateAsync(ct);
            return new ReenumerateResultInfo(source.Name, Kind, ReenumerateOutcome.Reenumerated, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Audio discovery source '{Source}' failed to re-enumerate", source.Name);
            return new ReenumerateResultInfo(source.Name, Kind, ReenumerateOutcome.Failed, ex.Message);
        }
    }

    private async Task StartSourceAsync(IAudioDiscoverySource source, CancellationToken ct)
    {
        try
        {
            await source.StartAsync(this, ct);
            inbox.Post(new SourceHealthChanged(diagnostics.SourceStarted(DiscoverySourceKind.Audio, source.Name)));
            logger.LogInformation("Audio discovery source '{Source}' started", source.Name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            inbox.Post(new SourceHealthChanged(diagnostics.SourceFailed(DiscoverySourceKind.Audio, source.Name, ex.Message)));
            logger.LogError(ex, "Audio discovery source '{Source}' failed to start", source.Name);
        }
    }
}
