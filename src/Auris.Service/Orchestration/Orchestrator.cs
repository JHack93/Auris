using Auris.Contracts.Pipe;
using Auris.Service.Commands;
using Auris.Service.Persistence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Orchestration;

/// <summary>
/// The single hub (src/Auris.Service/CLAUDE.md §3.1): one serialized loop over one mailbox, delegating to its
/// sub-modules in sequence. Implements the startup (§7) and shutdown (§8) sequences.
/// </summary>
public sealed class Orchestrator(
    OrchestratorMailbox mailbox,
    BootstrapCoordinator bootstrap,
    IPersistenceManager persistence,
    DeviceRegistry registry,
    PairingManager pairing,
    CommandRouter router,
    EventPublisher publisher,
    IHostApplicationLifetime lifetime,
    ILogger<Orchestrator> logger) : BackgroundService
{
    private ServicePhase Phase
    {
        get => router.Phase;
        set
        {
            router.Phase = value;
            publisher.ServiceStatusChanged(router.BuildStatus());
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _ = GatherBootstrapInputsAsync(stoppingToken);

        try
        {
            await foreach (var message in mailbox.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await HandleAsync(message, stoppingToken);
                    if (Phase == ServicePhase.Ready)
                    {
                        await publisher.FlushAsync(stoppingToken);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Orchestrator failed handling {Message}", message.GetType().Name);
                }

                if (message is ShutdownRequested)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

        await DrainAfterShutdownAsync();
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (mailbox.Post(new ShutdownRequested(completion)))
        {
            try
            {
                await completion.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                logger.LogWarning("Graceful shutdown exceeded the host shutdown timeout; forcing stop");
            }
        }

        await base.StopAsync(cancellationToken);
    }

    private async Task GatherBootstrapInputsAsync(CancellationToken cancellationToken)
    {
        try
        {
            // §7 step 1: the three reads are independent and run in parallel.
            var load = persistence.LoadAsync(cancellationToken);
            await Task.WhenAll(load, bootstrap.DiscoveryEnumerated);
            mailbox.Post(new BootstrapInputsReady(await load));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // Running on without persisted state would overwrite it at the first change: stop instead.
            logger.LogCritical(ex, "Bootstrap failed; stopping Auris Service");
            lifetime.StopApplication();
        }
    }

    private async ValueTask HandleAsync(OrchestratorMessage message, CancellationToken ct)
    {
        switch (message)
        {
            case CommandReceived command:
                await router.RouteAsync(command, ct);
                break;
            case PodArrived arrived:
                await OnPodArrivedAsync(arrived);
                break;
            case PodDeparted departed:
                await OnPodDepartedAsync(departed);
                break;
            case PodSessionChanged changed:
                OnPodSessionChanged(changed);
                break;
            case AudioEndpointArrived arrived:
                OnAudioArrived(arrived);
                break;
            case AudioEndpointDeparted departed:
                OnAudioDeparted(departed);
                break;
            case PairStateReported reported:
                OnPairStateReported(reported);
                break;
            case BootstrapInputsReady ready:
                OnBootstrapInputsReady(ready);
                break;
            case ShutdownRequested shutdown:
                await OnShutdownAsync(shutdown, ct);
                break;
        }
    }

    private async ValueTask OnPodArrivedAsync(PodArrived message)
    {
        if (Phase == ServicePhase.ShuttingDown)
        {
            await message.Transport.DisposeAsync();
            return;
        }

        var pod = registry.GetOrAddPod(message.Serial);
        if (pod.IsPresent)
        {
            // Enumeration snapshot and live event for the same device: idempotent upsert (§7 step 2).
            logger.LogDebug("Pod {Serial} reported again while attached; ignoring duplicate transport", message.Serial);
            await message.Transport.DisposeAsync();
            return;
        }

        logger.LogInformation("Pod {Serial} arrived", message.Serial);
        pod.Link.Attach(message.Transport);
        pod.SessionState = Pods.PodSessionState.Handshaking;
        pod.IsLive = false;
        publisher.PodChanged(pod);
    }

    private async ValueTask OnPodDepartedAsync(PodDeparted message)
    {
        if (!registry.TryGetPod(message.Serial, out var pod) || !pod.IsPresent)
        {
            return;
        }

        logger.LogInformation("Pod {Serial} departed", message.Serial);
        await pod.Link.DetachAsync();
        pod.SessionState = Pods.PodSessionState.Detached;
        pod.IsLive = false;

        if (Phase == ServicePhase.Ready)
        {
            pairing.RefreshAvailability(pod);
        }

        if (pod.IsPersisted)
        {
            publisher.PodChanged(pod);
        }

        publisher.PruneAndAnnounce();
    }

    private void OnPodSessionChanged(PodSessionChanged message)
    {
        if (!registry.TryGetPod(message.Serial, out var pod) || !pod.IsPresent || pod.Link.SessionId != message.SessionId)
        {
            return; // stale report from a session that has already been replaced
        }

        var wasLive = pod.IsLive;
        pod.SessionState = message.State;
        pod.IsLive = message.IsLive;
        pod.ProtocolVersion = message.ProtocolVersion;

        if (Phase == ServicePhase.Ready && wasLive != pod.IsLive)
        {
            pairing.RefreshAvailability(pod);
        }

        publisher.PodChanged(pod);
    }

    private void OnAudioArrived(AudioEndpointArrived message)
    {
        var audio = registry.UpsertPresentAudio(message.Endpoint);
        if (Phase == ServicePhase.Ready)
        {
            RefreshPairsOf(audio.EndpointId);
        }

        publisher.AudioChanged(audio);
    }

    private void OnAudioDeparted(AudioEndpointDeparted message)
    {
        if (!registry.TryGetAudio(message.EndpointId, out var audio) || !audio.IsPresent)
        {
            return;
        }

        audio.IsPresent = false;
        if (Phase == ServicePhase.Ready)
        {
            RefreshPairsOf(audio.EndpointId);
        }

        if (registry.IsAudioPersisted(audio))
        {
            publisher.AudioChanged(audio);
        }

        publisher.PruneAndAnnounce();
    }

    private void OnPairStateReported(PairStateReported message)
    {
        if (registry.TryGetPod(message.Serial, out var pod) && pairing.TryGet(message.Serial, out _))
        {
            pod.LastAudioState = message.Audio;
            publisher.PodChanged(pod);
        }
    }

    private void OnBootstrapInputsReady(BootstrapInputsReady message)
    {
        // §7 step 3: single serialized reconciliation of persisted state with everything discovered so far.
        registry.ApplyPersisted(message.State);
        pairing.RebuildFromRegistry();
        foreach (var pod in registry.Pods)
        {
            pairing.RefreshAvailability(pod);
        }

        publisher.PruneAndAnnounce();
        logger.LogInformation("Bootstrap complete: {PodCount} pods, {AudioCount} audio endpoints, {PairCount} pairs",
            registry.Pods.Count, registry.Audios.Count, pairing.Count);

        Phase = ServicePhase.Ready;
        bootstrap.MarkReady();
    }

    private async ValueTask OnShutdownAsync(ShutdownRequested message, CancellationToken ct)
    {
        // §8: commands queued before this point were already served (FIFO); everything after is rejected.
        logger.LogInformation("Shutting down");
        Phase = ServicePhase.ShuttingDown;

        await pairing.DisposeAllAsync();
        foreach (var pod in registry.Pods)
        {
            await pod.Link.DetachAsync();
        }

        try
        {
            await publisher.FlushAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Final persistence flush failed");
        }

        publisher.ServiceStopping();
        message.Completion.TrySetResult();
    }

    private void RefreshPairsOf(string endpointId)
    {
        foreach (var pod in registry.PodsPairedTo(endpointId))
        {
            pairing.RefreshAvailability(pod);
        }
    }

    private async Task DrainAfterShutdownAsync()
    {
        mailbox.Complete();
        while (mailbox.Reader.TryRead(out var late))
        {
            switch (late)
            {
                case CommandReceived command:
                    command.Reply.TrySetResult(CommandResult.Error(CommandStatus.ShuttingDown, "Auris Service is shutting down."));
                    break;
                case PodArrived arrived:
                    await arrived.Transport.DisposeAsync();
                    break;
                case ShutdownRequested shutdown:
                    shutdown.Completion.TrySetResult();
                    break;
            }
        }
    }
}
