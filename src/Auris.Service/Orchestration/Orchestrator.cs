using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Commands;
using Auris.Service.Diagnostics;
using Auris.Service.Hosting;
using Auris.Service.Persistence;
using Auris.Service.Pods;
using Auris.Service.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Orchestration;

/// <summary>
/// The single hub (docs/service/03-macro-architecture.md §3.1): one serialized loop over one mailbox, delegating to its
/// sub-modules in sequence. Implements the startup (docs/service/07-startup.md §7) and shutdown (docs/service/08-shutdown.md §8) sequences.
/// </summary>
public sealed class Orchestrator(
    OrchestratorMailbox mailbox,
    BootstrapCoordinator bootstrap,
    IPersistenceManager persistence,
    DeviceRegistry registry,
    PairingManager pairing,
    FirmwareUpdateManager firmware,
    LoaderInspector inspector,
    PodSetupManager podSetup,
    CommandRouter router,
    EventPublisher publisher,
    TraceSubscriptions traceSubscriptions,
    IHostApplicationLifetime lifetime,
    IShutdownCheckpoint checkpoint,
    ISettingsManager settings,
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

        // docs/service/20-trace-stream.md §20.4: a subscription can change from any pipe session's thread; the pairs are reached from this loop only.
        void OnTraceSubscriptionsChanged() => mailbox.Post(new TraceLevelsChanged());
        traceSubscriptions.Changed += OnTraceSubscriptionsChanged;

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
        finally
        {
            traceSubscriptions.Changed -= OnTraceSubscriptionsChanged;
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
            // docs/service/07-startup.md §7 step 1: the three reads are independent and run in parallel.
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
                await OnPodSessionChangedAsync(changed);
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
            case SourceHealthChanged changed:
                publisher.SourceHealthChanged(changed.Source);
                break;
            case RejectedDevicesChanged changed:
                publisher.RejectedDevicesChanged(changed.Devices);
                break;
            case PodLoaderAcknowledged acknowledged:
                OnPodLoaderAcknowledged(acknowledged);
                break;
            case PodReconnectRequested requested:
                OnPodReconnectRequested(requested);
                break;
            case PodTunablesTransferred transferred:
                OnPodTunablesTransferred(transferred);
                break;
            case LoaderArrived arrived:
                OnKnownLoaderArrived(firmware.OnLoaderArrived(arrived), arrived.Path);
                if (!firmware.IsRunning(arrived.Serial))
                {
                    podSetup.OnLoaderArrived(arrived.Serial, arrived.Path);
                }

                break;
            case LoaderDeparted departed:
                var gone = firmware.OnLoaderDeparted(departed.Path);
                inspector.Forget(departed.Path);
                OnKnownLoaderDeparted(gone);
                if (gone is not null && !firmware.IsLoaderPresent(gone))
                {
                    podSetup.OnLoaderDeparted(gone);
                }

                break;
            case PodDetectionTimedOut timedOut:
                podSetup.OnTimedOut(timedOut.Window);
                break;
            case LoaderInspected inspected:
                OnLoaderInspected(inspected);
                break;
            case PipeClientDisconnected disconnected:
                podSetup.OnClientDisconnected(disconnected.ClientId);
                break;
            case FirmwareUpdateReported reported:
                OnFirmwareUpdateReported(reported.Info);
                break;
            case BootstrapInputsReady ready:
                OnBootstrapInputsReady(ready);
                break;
            case TraceLevelsChanged:
                pairing.RefreshTraceLevels();
                break;
            case ShutdownRequested shutdown:
                await OnShutdownAsync(shutdown, ct);
                break;
#if AURIS_DEV_TOOLS
            case PodDropRequested drop:
                await OnPodDropRequestedAsync(drop);
                break;
            case StateReloadRequested reload:
                await OnStateReloadRequestedAsync(reload, ct);
                break;
#endif
        }
    }

#if AURIS_DEV_TOOLS
    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21: the detach a departure would have caused, without unplugging anything. One-way on its own — nothing
    /// reconnects the Pod by itself, the same shape as Windows' own "safely remove" — but a real USB Pod is still
    /// present, so a <c>re-enumerate</c> opens it again as a fresh session; no physical replug is needed.
    /// </summary>
    private async ValueTask OnPodDropRequestedAsync(PodDropRequested message)
    {
        if (!registry.TryGetPod(message.Serial, out var pod) || !pod.IsPresent)
        {
            message.Reply.TrySetResult(CommandResult.Error(CommandStatus.Conflict, $"Pod {message.Serial} has no live session to drop."));
            return;
        }

        logger.LogInformation("Pod {Serial} dropped on request", message.Serial);
        pairing.NoteCommand(message.Serial, "drop-pod", "the Pod's session is being detached");
        await DetachAsync(pod);
        message.Reply.TrySetResult(CommandResult.Ok(
            message: $"Dropped Pod {message.Serial}. Its transport is closed; re-enumerate to bring it back."));
    }

    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21: re-reads <c>state.json</c> and reconciles it exactly as bootstrap does (docs/service/07-startup.md §7 step 3) — every runtime pair is
    /// destroyed and rebuilt from the file. A working pair really is torn down and recreated, which is why this is a
    /// developer command and not something a normal release carries.
    /// </summary>
    private async ValueTask OnStateReloadRequestedAsync(StateReloadRequested message, CancellationToken ct)
    {
        var state = await persistence.LoadAsync(ct);

        pairing.NoteCommandToAll("reload-state", "this pair is being destroyed and rebuilt from state.json");
        await pairing.DisposeAllAsync();
        registry.ClearPersistedAttributes();
        ApplyAbsorptions(registry.ApplyPersisted(state));
        pairing.RebuildFromRegistry();
        pairing.NoteCommandToAll("reload-state", "rebuilt from state.json");
        foreach (var pod in registry.Pods)
        {
            pairing.SendPodName(pod); // the reloaded file may name the Pod differently
            pairing.RefreshAvailability(pod);
        }

        // Memory now mirrors the file: anything still marked dirty would write back what was just read.
        registry.IsDirty = false;
        publisher.PruneAndAnnounce();
        foreach (var pod in registry.Pods)
        {
            publisher.PodChanged(pod);
        }

        foreach (var audio in registry.Audios)
        {
            publisher.AudioChanged(audio);
        }

        logger.LogInformation("State reloaded: {PodCount} pods, {AudioCount} audio endpoints, {PairCount} pairs",
            registry.Pods.Count, registry.Audios.Count, pairing.Count);
        message.Reply.TrySetResult(CommandResult.Ok(router.BuildStatus(),
            $"Reloaded state.json: {registry.Pods.Count} pods, {registry.Audios.Count} audio endpoints, {pairing.Count} pairs."));
    }
#endif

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
            // Enumeration snapshot and live event for the same device: idempotent upsert (docs/service/07-startup.md §7 step 2).
            logger.LogDebug("Pod {Serial} reported again while attached; ignoring duplicate transport", message.Serial);
            await message.Transport.DisposeAsync();
            return;
        }

        logger.LogInformation("Pod {Serial} arrived", message.Serial);
        pod.SessionState = Pods.PodSessionState.Handshaking;
        pod.IsLive = false;
        pod.ProtocolVersion = null;
        pod.FirmwareVersion = null;
        pod.StatusDetail = null; // a fresh transport carries none of the previous session's verdict (docs/service/21-pipe-surface-audit.md §21)
        pod.AwaitsRegistration = true;
        // docs/root/05-interoperability.md §5.3: what a Dev-Release Service sends right after the handshake — the saved overrides, or an empty set.
        pod.Link.SetTunables((pod.Tunables ?? Pods.PodTunables.None).ToSetPayload());
        pod.Link.Attach(message.Transport); // sends HandshakeRequest on every fresh transport (docs/service/16-pod-protocol.md §16.2)
        publisher.PodChanged(pod);
    }

    private async ValueTask OnPodDepartedAsync(PodDeparted message)
    {
        // Only the loss of the transport actually attached counts; a duplicate that was never attached is ignored.
        if (registry.TryGetPod(message.Serial, out var pod) && pod.Link.IsAttachedTo(message.Transport))
        {
            logger.LogInformation("Pod {Serial} departed", message.Serial);
            await DetachAsync(pod);
        }
    }

    private async ValueTask DetachAsync(PodEntry pod)
    {
        await pod.Link.DetachAsync();
        var wasLive = pod.IsLive;
        pod.SessionState = Pods.PodSessionState.Detached;
        pod.IsLive = false;
        pod.StatusDetail = null;
        pod.ClearTunablesTransfer(); // what the Pod adopted lived in its RAM, for that session only (docs/pod/09-runtime-tunables.md §9.1)

        if (Phase == ServicePhase.Ready)
        {
            pairing.RefreshAvailability(pod);
        }

        if (pod.IsPersisted)
        {
            publisher.PodChanged(pod);
        }

        if (wasLive)
        {
            AnnouncePairedAudio(pod);
        }

        publisher.PruneAndAnnounce();
    }

    /// <summary>A paired endpoint's Active/Idle status follows its Pod's liveness (docs/service/06-entity-lifecycle.md §6.3), so it changes with it.</summary>
    private void AnnouncePairedAudio(PodEntry pod)
    {
        if (pod.PairedAudioId is { } audioId && registry.TryGetAudio(audioId, out var audio))
        {
            publisher.AudioChanged(audio);
        }
    }

    private async ValueTask OnPodSessionChangedAsync(PodSessionChanged message)
    {
        if (!registry.TryGetPod(message.Serial, out var pod) || !pod.IsPresent || pod.Link.SessionId != message.SessionId)
        {
            return; // stale report from a session that has already been replaced
        }

        if (message.State == Pods.PodSessionState.Closed)
        {
            // The transport closed on its own (broken pipe, device error): the Pod is gone whether or not its discovery
            // source also reports the departure — a later report for the same transport is then a no-op.
            logger.LogInformation("Pod {Serial} transport closed", message.Serial);
            await DetachAsync(pod);
            return;
        }

        var wasLive = pod.IsLive;
        pod.SessionState = message.State;
        pod.IsLive = message.IsLive;
        pod.ProtocolVersion = message.ProtocolVersion;
        pod.FirmwareVersion = message.FirmwareVersion;
        if (message.BuildType is { } buildType)
        {
            pod.BuildType = buildType;
        }

        pod.StatusDetail = message.Detail; // docs/service/21-pipe-surface-audit.md §21: PodLink computes this and it used to end here
        Register(pod, message.FirmwareVersion);

        if (Phase == ServicePhase.Ready && wasLive != pod.IsLive)
        {
            pairing.SendPodName(pod); // docs/service/16-pod-protocol.md §16.7: first, so the Pod knows its name before anything it shows
            pairing.RefreshAvailability(pod);
        }

        publisher.PodChanged(pod);
        if (wasLive != pod.IsLive)
        {
            AnnouncePairedAudio(pod);
        }

        firmware.OnPodSession(pod); // docs/service/23-pod-firmware-update.md §23.1 step 4: an update waiting for the Pod to come back learns its firmware
    }

    /// <summary>
    /// docs/service/06-entity-lifecycle.md §6.1: the first handshake reply on a transport — compatible or not, it is an Auris Pod — saves the Pod.
    /// Once per transport, so a Pod forgotten while connected is saved again only by a new connection, not by a later session change.
    /// </summary>
    private void Register(PodEntry pod, FirmwareVersion? firmwareVersion)
    {
        if (!pod.AwaitsRegistration || firmwareVersion is null)
        {
            return;
        }

        pod.AwaitsRegistration = false;
        if (!pod.IsRegistered)
        {
            pod.IsRegistered = true;
            registry.IsDirty = true;
            logger.LogInformation("Pod {Serial} registered on this PC", pod.Serial);
        }
    }

    /// <summary>
    /// docs/root/05-interoperability.md §5.3: the Pod's echo is what it actually runs on — clamped values included — and is shown beside
    /// what was saved. A transfer that got no echo leaves the table unknown.
    /// </summary>
    private void OnPodTunablesTransferred(PodTunablesTransferred message)
    {
        if (!registry.TryGetPod(message.Serial, out var pod) || !pod.IsPresent || pod.Link.SessionId != message.SessionId)
        {
            return;
        }

        pod.ApplyTunablesTransfer(message.Status, message.Echo, message.Detail);
        publisher.PodChanged(pod);
    }

    private void OnPodLoaderAcknowledged(PodLoaderAcknowledged message)
    {
        if (registry.TryGetPod(message.Serial, out var pod) && pod.Link.SessionId == message.SessionId)
        {
            firmware.OnAcknowledged(message.Serial);
        }
    }

    /// <summary>
    /// docs/service/16-pod-protocol.md §16.5: the Pod's own request for what <c>reconnect-pod</c> does. Only for the session it came on, and
    /// never while one is already handshaking — its frames are dropped as pre-handshake then anyway, so a second request cannot restart it twice.
    /// </summary>
    private void OnPodReconnectRequested(PodReconnectRequested message)
    {
        if (!registry.TryGetPod(message.Serial, out var pod) || pod.Link.SessionId != message.SessionId
            || pod.SessionState == PodSessionState.Handshaking)
        {
            return;
        }

        // Ahead of the restart, so the trace shows the cause before the suspension it brings (docs/service/20-trace-stream.md §20.1).
        pairing.NoteCommand(pod.Serial, "reconnect-request", "the Pod asked for a fresh session");
        pod.Link.RestartHandshake();
    }

    /// <summary>
    /// docs/service/23-pod-firmware-update.md §23.4: a known Pod's loader came. Unknown serials are never touched here — the loader may be someone's
    /// unrelated RP2350 board — and announce nothing. An update running on the Pod expects its loader; otherwise the board is read first, and
    /// the Pod shows as in its loader only if its flash still holds an Auris image (docs/root/05-interoperability.md §5.8).
    /// </summary>
    private void OnKnownLoaderArrived(string serial, string path)
    {
        if (!registry.TryGetPod(serial, out var pod))
        {
            logger.LogDebug("Boot ROM loader {Serial} is not a known Pod; leaving it alone", serial);
            return;
        }

        if (firmware.IsRunning(serial))
        {
            pod.InLoader = true;
            publisher.PodChanged(pod);
            return;
        }

        inspector.Request(serial, path, fresh: true);
    }

    private void OnKnownLoaderDeparted(string? serial)
    {
        if (serial is null || !registry.TryGetPod(serial, out var pod) || firmware.IsLoaderPresent(serial))
        {
            return;
        }

        pod.InLoader = false;
        publisher.PodChanged(pod);
        publisher.PruneAndAnnounce();
    }

    /// <summary>A loader was read: a known Pod is in its loader only with an Auris image; Pod setup may list it as a candidate.</summary>
    private void OnLoaderInspected(LoaderInspected inspected)
    {
        if (!inspector.OnInspected(inspected, firmware.LoaderOf(inspected.Serial)?.Path == inspected.Path))
        {
            return;
        }

        if (registry.TryGetPod(inspected.Serial, out var pod) && !firmware.IsRunning(inspected.Serial))
        {
            var holdsAuris = inspected.Report.AurisImage is not null;
            if (!holdsAuris)
            {
                logger.LogInformation("Pod {Serial} is in its loader with no Auris image; shown as disconnected", inspected.Serial);
            }

            pod.InLoader = holdsAuris;
            if (inspected.Report.AurisImage is { } image)
            {
                pod.BuildType = image.BuildType; // what an install on it keeps (docs/nexus/11-updates.md §11)
            }

            publisher.PodChanged(pod);
            publisher.PruneAndAnnounce();
        }

        podSetup.OnLoaderInspected(inspected.Serial, inspected.Report);
    }

    private void OnFirmwareUpdateReported(FirmwareUpdateInfo info)
    {
        firmware.OnReported(info);
        publisher.FirmwareUpdateChanged(info);
        podSetup.OnFirmwareUpdateReported(info);
        if (registry.TryGetPod(info.Serial, out var pod))
        {
            pod.UpdatePhase = info.Phase is FirmwareUpdatePhase.Done or FirmwareUpdatePhase.Failed or FirmwareUpdatePhase.Cancelled
                ? null
                : info.Phase;
            publisher.PodChanged(pod);

            // An update that ended with the Pod still in its loader (failed, or cancelled after entering it): what the board holds now decides.
            if (pod.UpdatePhase is null && firmware.LoaderOf(info.Serial) is { } loader)
            {
                pod.InLoader = false;
                inspector.Request(info.Serial, loader.Path, fresh: true);
            }
        }

        publisher.PruneAndAnnounce();
    }

    private void OnAudioArrived(AudioEndpointArrived message)
    {
        // First report or a metadata change (a Windows rename included, docs/service/17-audio-endpoint-identity.md §17.4). Before bootstrap there is no persisted
        // state to resolve against yet: the endpoint stays ephemeral until docs/service/07-startup.md §7 step 3.
        var (audio, absorptions) = registry.BindArrivedAudio(message.Endpoint);
        ApplyAbsorptions(absorptions);
        if (Phase == ServicePhase.Ready)
        {
            RefreshPairsOf(audio.Id); // a live paired Pod is re-sent AudioName if the name it shows changed (docs/service/16-pod-protocol.md §16.4)
        }

        publisher.AudioChanged(audio);
    }

    private void OnAudioDeparted(AudioEndpointDeparted message)
    {
        var (departed, absorptions) = registry.UnbindAudio(message.EndpointId);
        if (departed is not { } audio)
        {
            return;
        }

        ApplyAbsorptions(absorptions); // the departure may have lifted an ambiguity for endpoints still present
        if (Phase == ServicePhase.Ready)
        {
            RefreshPairsOf(audio.Id);
        }

        if (registry.IsAudioPersisted(audio))
        {
            publisher.AudioChanged(audio);
        }

        publisher.PruneAndAnnounce();
    }

    /// <summary>An ephemeral entity clients may already have seen became a persisted one: announce both sides.</summary>
    private void ApplyAbsorptions(IReadOnlyList<AudioAbsorption> absorptions)
    {
        foreach (var absorption in absorptions)
        {
            publisher.AudioRemoved(absorption.AbsorbedId);
            if (Phase == ServicePhase.Ready)
            {
                RefreshPairsOf(absorption.Target.Id);
            }

            publisher.AudioChanged(absorption.Target);
        }
    }

    private void OnPairStateReported(PairStateReported message)
    {
        if (registry.TryGetPod(message.Serial, out var pod) && pairing.TryGet(message.Serial, out _))
        {
            pod.LastAudioState = message.Audio;
            publisher.PodChanged(pod);
            publisher.PairChanged(message.State);
        }
    }

    private void OnBootstrapInputsReady(BootstrapInputsReady message)
    {
        // docs/service/07-startup.md §7 step 3: single serialized reconciliation of persisted state with everything discovered so far.
        ApplyAbsorptions(registry.ApplyPersisted(message.State)); // Phase is not Ready yet: pairs are rebuilt right below
        pairing.RebuildFromRegistry();
        foreach (var pod in registry.Pods)
        {
            pairing.SendPodName(pod); // a Pod live before bootstrap could not be told a name that was not loaded yet
            pairing.RefreshAvailability(pod);

            // Nor its saved tunables (docs/root/05-interoperability.md §5.3): a Pod still handshaking takes them with its own transfer; one that
            // already had an empty set gets them now.
            pod.Link.SetTunables((pod.Tunables ?? Pods.PodTunables.None).ToSetPayload());
            if (pod.Tunables is not null)
            {
                pod.Link.TransferTunables();
            }
            if (firmware.LoaderOf(pod.Serial) is { } loader && !firmware.IsRunning(pod.Serial))
            {
                inspector.Request(pod.Serial, loader.Path, fresh: true); // a loader seen before its Pod was known from state.json
            }
        }

        publisher.PruneAndAnnounce();
        logger.LogInformation("Bootstrap complete: {PodCount} pods, {AudioCount} audio endpoints, {PairCount} pairs",
            registry.Pods.Count, registry.Audios.Count, pairing.Count);

        Phase = ServicePhase.Ready;
        bootstrap.MarkReady();
    }

    private async ValueTask OnShutdownAsync(ShutdownRequested message, CancellationToken ct)
    {
        // docs/service/08-shutdown.md §8: commands queued before this point were already served (FIFO); everything after is rejected.
        logger.LogInformation("Shutting down");
        Phase = ServicePhase.ShuttingDown;

        // Pairs first, so no StateSync can follow ServiceStopping; detaching then flushes it to every compatible Pod (docs/service/16-pod-protocol.md §16.5).
        checkpoint.Report(ShutdownPhaseHints.PodDetach(settings.Current));
        await firmware.StopAllAsync(); // a Pod mid-update stays in its loader, where an update can be retried (docs/service/23-pod-firmware-update.md §23.1)
        await pairing.DisposeAllAsync();
        foreach (var pod in registry.Pods)
        {
            pod.Link.TrySend(new ServiceStopping());
        }

        await Task.WhenAll(registry.Pods.Select(pod => pod.Link.DetachAsync().AsTask()));

        checkpoint.Report(ShutdownPhaseHints.PersistenceFlush(settings.Current));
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

    private void RefreshPairsOf(Guid audioId)
    {
        foreach (var pod in registry.PodsPairedTo(audioId))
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
