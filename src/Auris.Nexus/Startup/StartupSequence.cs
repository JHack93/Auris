using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Settings;
using Auris.Nexus.State;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Startup;

/// <summary>
/// docs/nexus/03-lifecycle.md §3.3, minus the windows: the ordered work the splash screen drives — load local
/// settings, make sure Service is running, connect, wait out its bootstrap phase, hydrate — with every step
/// reporting progress so a UI can narrate it, and every failure landing in a named outcome rather than a hang.
/// The splash and main Photino windows are the front-end's job; this type is what they call.
/// </summary>
public sealed class StartupSequence(
    ServiceStarter serviceStarter,
    NexusClient client,
    NexusState state,
    LocalSettingsStore settings,
    UiStateStore uiState,
    SettingsMirror mirror,
    ILogger<StartupSequence> logger)
{
    public event Action<StartupStep>? Progress;

    /// <summary>
    /// Skips the SCM step (docs/nexus/03-lifecycle.md §3.3 step 2). For a developer running Auris Service straight from `dotnet run`, which is
    /// a live Service that the Service Control Manager has never heard of — the pipe is up, but there is no
    /// <c>AurisService</c> to query or start. Never set in a real launch, where the absence of the service is
    /// exactly the failure this step exists to report.
    /// </summary>
    public bool SkipServiceStart { get; set; }

    public async Task<StartupResult> RunAsync(CancellationToken cancellationToken = default)
    {
        Report(StartupStep.LoadingSettings);
        await settings.LoadAsync(cancellationToken);
        await uiState.LoadAsync(cancellationToken);

#if AURIS_DEV_TOOLS
        // Dev-Release only (docs/nexus/07-release-variants.md §7.2): a developer's connection-timing overrides, applied before the first connect.
        // In a normal build these settings do not exist, and this line is not in the binary — a user's Nexus
        // reconnects on its shipped policy with nothing to configure.
        client.Options = DevConnectionSettings.Apply(client.Options, settings);
#endif

        Report(StartupStep.StartingService);
        // ServiceController is synchronous, and WaitForStatus can block for the whole timeout. The caller is the
        // splash, on the UI thread, so it runs on the pool — otherwise the window freezes while it waits.
        var outcome = SkipServiceStart
            ? ServiceStartOutcome.AlreadyRunning
            : await Task.Run(() => serviceStarter.EnsureRunning(client.Options.ServiceStartTimeout), cancellationToken);
        if (outcome is ServiceStartOutcome.Failed or ServiceStartOutcome.TimedOut)
        {
            return StartupResult.Failure(
                StartupStep.StartingService,
                outcome == ServiceStartOutcome.TimedOut ? "Splash_ErrorStartTimeout" : "Splash_ErrorStart",
                $"Service start: {outcome}");
        }

        try
        {
            Report(StartupStep.Connecting);
            var snapshot = await client.ConnectAsync(cancellationToken);

            Report(StartupStep.Hydrating);
            state.Apply(snapshot);

            // docs/root/05-interoperability.md §5.2: Service's values of the mirrored settings are authoritative. Pulled once here; reconnects and
            // setting-changed pushes keep them current from now on. Never fails startup.
            await mirror.SyncFromServiceAsync(cancellationToken);

            // So a restart left pending from a previous run is visible at once, not only once Settings is opened.
            await state.RefreshServiceSettingsAsync();

            logger.LogInformation(
                "Connected to Auris Service {Version} (protocol {Protocol}): {Pods} pod(s), {Audio} endpoint(s)",
                snapshot.Status.ServiceVersion,
                snapshot.Status.ProtocolVersion,
                snapshot.Pods.Count,
                snapshot.Audio.Count);

            Report(StartupStep.Ready);
            return StartupResult.Success(snapshot);
        }
        catch (NexusConnectionRejectedException ex) when (ex.Rejection.Reason == ConnectionRejectionReason.NotActiveConsoleSession)
        {
            logger.LogError(ex, "Auris Service refused this session");
            return StartupResult.Failure(StartupStep.Connecting, "Connection_NotConsoleSession", ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Startup failed while connecting to Auris Service");
            return StartupResult.Failure(StartupStep.Connecting, "Splash_ErrorConnect", ex.Message);
        }
    }

    private void Report(StartupStep step)
    {
        logger.LogDebug("Startup: {Step}", step);
        Progress?.Invoke(step);
    }
}

public enum StartupStep
{
    LoadingSettings,
    StartingService,
    Connecting,
    Hydrating,
    Ready,
}

/// <param name="ErrorKey">The resource key of what the splash says on failure.</param>
/// <param name="Error">The technical reason: for the log, the headless harness and a developer build's splash.</param>
public sealed record StartupResult(bool Succeeded, StartupStep FailedAt, string? ErrorKey, string? Error, NexusSnapshot? Snapshot)
{
    public static StartupResult Success(NexusSnapshot snapshot) => new(true, StartupStep.Ready, null, null, snapshot);

    public static StartupResult Failure(StartupStep step, string errorKey, string error) => new(false, step, errorKey, error, null);
}
