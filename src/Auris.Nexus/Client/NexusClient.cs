using System.Diagnostics;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Microsoft.Extensions.Logging;

// Auris.Contracts also defines TraceLevel; System.Diagnostics is here only for Stopwatch.
using TraceLevel = Auris.Contracts.Pipe.TraceLevel;

namespace Auris.Nexus.Client;

/// <summary>
/// Nexus's single client of Auris Service's named pipe (docs/nexus/04-communication.md §4). It owns the connection for
/// the app's whole lifetime past startup: the typed command surface, the typed events that replace any re-query,
/// and the reconnect-then-rehydrate cycle every consumer depends on. Nothing else in Nexus opens a pipe, and
/// nothing in Nexus reads Core Audio, USB or state.json by any other route (root CLAUDE.md §4.2, docs/root/05-interoperability.md §5.1).
/// </summary>
public sealed class NexusClient : IAsyncDisposable
{
    private readonly ILogger<NexusClient> _logger;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lock _bufferGate = new();
    private readonly List<PipeEvent> _buffered = [];
    private bool _hydrating;
    private NexusPipeConnection? _connection;
    private Task _supervisor = Task.CompletedTask;
    private volatile bool _disposed;

    public NexusClient(NexusClientOptions options, ILogger<NexusClient> logger)
    {
        Options = options;
        _logger = logger;
    }

    /// <summary>
    /// The shipped connection policy. Settable because a Dev-Release build lets a developer override it from the
    /// Developer Tools settings category (docs/nexus/07-release-variants.md §7.2) — read when a connection is opened, so a
    /// change applies from the next connect. A normal build has no way to reach this: there is no such setting in it.
    /// </summary>
    public NexusClientOptions Options { get; set; }

    public NexusConnectionState State { get; private set; } = NexusConnectionState.Disconnected;

    /// <summary>
    /// Why Service refused the latest connection attempt, while it keeps refusing (docs/service/10-security.md §10.1); null once
    /// connected or when the failure was anything else. A change raises <see cref="ConnectionStateChanged"/> too.
    /// </summary>
    public ConnectionRejectedInfo? Rejection { get; private set; }

    /// <summary>Raised on every <see cref="State"/> or <see cref="Rejection"/> change — the disconnected-state UI's only input.</summary>
    public event Action<NexusConnectionState>? ConnectionStateChanged;

    /// <summary>
    /// Raised after every successful (re)connect, carrying the full re-read. Consumers replace their mirror with it
    /// rather than merging it in — after a drop there is no telling what was missed.
    /// </summary>
    public event Action<NexusSnapshot>? Hydrated;

    public event Action<ServiceStatusInfo>? ServiceStatusChanged;
    public event Action? ServiceStopping;
    public event Action<PodInfo>? PodChanged;
    public event Action<string>? PodRemoved;
    public event Action<AudioInfo>? AudioChanged;
    public event Action<string>? AudioRemoved;
    public event Action<SettingInfo>? SettingChanged;
    public event Action<PairStateInfo>? PairChanged;
    public event Action<DiscoverySourceInfo>? SourceHealthChanged;
    public event Action<IReadOnlyList<RejectedDeviceInfo>>? RejectedChanged;
    public event Action<FirmwareUpdateInfo>? FirmwareUpdateChanged;

    /// <summary>
    /// The Pod-creation session this connection holds moved (docs/root/05-interoperability.md §5.8). Service sends it to the holder only, and
    /// the session dies with the connection, so it is never part of the mirror or of hydration.
    /// </summary>
    public event Action<PodDetectionInfo>? PodDetectionChanged;

    /// <summary>Every event as it arrived, before typing — the trace terminal's raw feed (docs/nexus/07-release-variants.md §7.3) and a debug aid.</summary>
    public event Action<PipeEvent>? RawEvent;

    // ---- Connection lifecycle -------------------------------------------------------------------------------

    /// <summary>
    /// Connects, waits out Service's own <see cref="ServicePhase.Initializing"/> phase within a bounded budget
    /// (docs/nexus/03-lifecycle.md §3.3 step 3), hydrates, and from then on keeps the connection up by itself.
    /// </summary>
    public async Task<NexusSnapshot> ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        NexusSnapshot snapshot;
        try
        {
            snapshot = await OpenAndHydrateAsync(initial: true, cancellationToken);
        }
        catch (NexusConnectionRejectedException ex)
        {
            SetState(NexusConnectionState.Disconnected, ex.Rejection);
            throw;
        }

        _supervisor = SuperviseAsync();
        return snapshot;
    }

    private async Task<NexusSnapshot> OpenAndHydrateAsync(bool initial, CancellationToken cancellationToken)
    {
        // A retry that happens while the UI already says Disconnected leaves it saying that, rather than flapping
        // Disconnected → Connecting → Disconnected once per attempt for as long as Service is away.
        if (initial)
        {
            SetState(NexusConnectionState.Connecting);
        }

        // From the moment the read loop can deliver anything until the snapshot has been handed out, events are
        // held rather than raised. The snapshot is read across several round trips, so an event that lands during
        // it describes a state *newer* than part of what the snapshot says — raise it first and the snapshot
        // overwrites it, and the change is simply lost until something unrelated happens to change again.
        lock (_bufferGate)
        {
            _hydrating = true;
            _buffered.Clear();
        }

        await _connectionLock.WaitAsync(cancellationToken);
        try
        {
            var connection = new NexusPipeConnection(Options.PipeName, OnEvent, _logger, Options.StopWait);
            await connection.OpenAsync(Options.ConnectTimeout, cancellationToken);
            _connection = connection;
        }
        finally
        {
            _connectionLock.Release();
        }

        var status = await WaitForReadyAsync(cancellationToken);
        var snapshot = await HydrateAsync(status, cancellationToken);
        SetState(NexusConnectionState.Connected, rejection: null);
        Hydrated?.Invoke(snapshot);
        DrainBufferedEvents();
        return snapshot;
    }

    /// <summary>Replays what arrived during hydration, in arrival order, on top of the snapshot it raced.</summary>
    private void DrainBufferedEvents()
    {
        PipeEvent[] pending;
        lock (_bufferGate)
        {
            pending = [.. _buffered];
            _buffered.Clear();
            _hydrating = false;
        }

        if (pending.Length > 0)
        {
            _logger.LogDebug("Replaying {Count} event(s) that arrived during hydration", pending.Length);
        }

        foreach (var @event in pending)
        {
            Dispatch(@event);
        }
    }

    private async Task<ServiceStatusInfo> WaitForReadyAsync(CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            var response = await SendAsync("status", cancellationToken);
            if (response.Status == CommandStatus.Ok)
            {
                var status = Deserialize<ServiceStatusInfo>(response.Data, "status");
                if (status.Phase != ServicePhase.Initializing)
                {
                    return status;
                }
            }
            else if (response.Status != CommandStatus.Initializing)
            {
                throw new NexusCommandException("status", response.Status, response.Message);
            }

            if (elapsed.Elapsed > Options.InitializingBudget)
            {
                throw new TimeoutException($"Auris Service was still initializing after {Options.InitializingBudget.TotalSeconds:0}s.");
            }

            await Task.Delay(Options.InitializingRetryDelay, cancellationToken);
        }
    }

    /// <summary>
    /// The full re-read of docs/nexus/03-lifecycle.md §3.3 step 4 / docs/nexus/04-communication.md §4: lists first, then <c>pair-status</c> for every paired Pod, since
    /// <c>pair-changed</c> hands a newly-subscribed client nothing about the state as it stands right now.
    /// </summary>
    public async Task<NexusSnapshot> HydrateAsync(ServiceStatusInfo? status = null, CancellationToken cancellationToken = default)
    {
        status ??= await StatusAsync(cancellationToken);
        var pods = await ListPodsAsync(cancellationToken);
        var audio = await ListAudioAsync(cancellationToken);

        var pairs = new List<PairStateInfo>();
        foreach (var pod in pods.Where(p => p.PairedAudioId is not null))
        {
            var pair = await TryPairStatusAsync(pod.Serial, cancellationToken);
            if (pair is not null)
            {
                pairs.Add(pair);
            }
        }

        return new NexusSnapshot(status, pods, audio, pairs, await TrySourcesAsync(cancellationToken), await TryFirmwareUpdatesAsync(cancellationToken));
    }

    /// <summary>
    /// The firmware updates still running, for the snapshot (docs/nexus/11-updates.md §11): their progress is otherwise unknown until
    /// Service's next push. Best effort: a Service from before <c>list-firmware-updates</c> refuses it, and the Firmware tab
    /// then shows only the Pod's status until that push.
    /// </summary>
    private async Task<IReadOnlyList<FirmwareUpdateInfo>> TryFirmwareUpdatesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await ListFirmwareUpdatesAsync(cancellationToken);
        }
        catch (NexusCommandException ex)
        {
            _logger.LogDebug(ex, "Couldn't read running firmware updates during hydration");
            return [];
        }
    }

    /// <summary>
    /// Discovery-source health for the snapshot (docs/nexus/05-screens.md §5.9). Best effort: a Service that cannot answer <c>health</c> still
    /// hydrates, with no sources known, rather than failing the whole re-read over a diagnostic.
    /// </summary>
    private async Task<IReadOnlyList<DiscoverySourceInfo>> TrySourcesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await HealthAsync(cancellationToken)).Sources;
        }
        catch (NexusCommandException ex)
        {
            _logger.LogDebug(ex, "Couldn't read discovery-source health during hydration");
            return [];
        }
    }

    /// <summary>
    /// Watches the live connection and, on an unexpected drop, reconnects with bounded backoff and re-runs the same
    /// hydration startup does (docs/nexus/04-communication.md §4). A graceful <c>service-stopping</c> is not special-cased: the connection closing
    /// afterwards looks the same from here, and reconnecting is the right answer either way once Service is back.
    /// </summary>
    private async Task SuperviseAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            var connection = _connection;
            if (connection is null)
            {
                return;
            }

            try
            {
                await connection.Closed.WaitAsync(_shutdown.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_shutdown.IsCancellationRequested || _disposed)
            {
                return;
            }

            _logger.LogWarning("Lost the connection to Auris Service; reconnecting");
            SetState(NexusConnectionState.Reconnecting);

            // Clear the field only if it still holds this connection, so a racing DisposeAsync that already took it
            // owns disposing it; the dispose itself is idempotent either way.
            Interlocked.CompareExchange(ref _connection, null, connection);
            await connection.DisposeAsync();

            if (!await ReconnectAsync())
            {
                return;
            }
        }
    }

    /// <summary>
    /// Reconnects, and keeps reconnecting. <see cref="NexusClientOptions.ReconnectMaxAttempts"/> is not a budget
    /// after which Nexus stops caring — it is when it stops pretending: the first attempts are a fast burst that
    /// covers the common case (Service restarting), and once they are spent the state goes
    /// <see cref="NexusConnectionState.Disconnected"/> so the UI can say so, while attempts continue at the capped
    /// delay until the connection is back or Nexus is shutting down. A companion app whose service returns after a
    /// minute should notice by itself; requiring the user to restart Nexus would be a worse answer than a slow retry.
    /// </summary>
    private async Task<bool> ReconnectAsync()
    {
        var delay = Options.ReconnectInitialDelay;
        for (var attempt = 1; !_shutdown.IsCancellationRequested; attempt++)
        {
            try
            {
                await Task.Delay(delay, _shutdown.Token);
                await OpenAndHydrateAsync(initial: false, _shutdown.Token);
                _logger.LogInformation("Reconnected to Auris Service after {Attempts} attempt(s)", attempt);
                return true;
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
                // Only our own shutdown ends this loop. A connect that timed out also surfaces as a cancellation —
                // the connect timeout is a linked CancelAfter — and that is an ordinary failed attempt, not a reason
                // to stop reconnecting. Conflating the two is what made an unreachable Service permanent.
                return false;
            }
            catch (NexusConnectionRejectedException ex)
            {
                // Refused, not unreachable: the fast burst cannot help, so say so at once. Keep trying at the capped
                // delay all the same — the user may yet sign in at the console, which makes this session the active one.
                _logger.LogDebug(ex, "Reconnect attempt {Attempt} refused", attempt);
                SetState(NexusConnectionState.Disconnected, ex.Rejection);
                delay = Options.ReconnectMaxDelay;
            }
            catch (Exception ex)
            {
                if (attempt == Options.ReconnectMaxAttempts)
                {
                    _logger.LogWarning(
                        "Auris Service still unreachable after {Attempts} attempts; showing disconnected and retrying every {Delay}",
                        attempt,
                        Options.ReconnectMaxDelay);
                    SetState(NexusConnectionState.Disconnected);
                }
                else
                {
                    _logger.LogDebug(ex, "Reconnect attempt {Attempt} failed", attempt);
                }

                delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * Options.ReconnectBackoffFactor, Options.ReconnectMaxDelay.TotalMilliseconds));
            }
        }

        return false;
    }

    private void SetState(NexusConnectionState state) => SetState(state, Rejection);

    private void SetState(NexusConnectionState state, ConnectionRejectedInfo? rejection)
    {
        if (State == state && Rejection == rejection)
        {
            return;
        }

        State = state;
        Rejection = rejection;
        ConnectionStateChanged?.Invoke(state);
    }

    // ---- Command surface (docs/service/15-implementation.md §15.4) ------------------------------------------------

    public async Task<ServiceStatusInfo> StatusAsync(CancellationToken cancellationToken = default) =>
        Deserialize<ServiceStatusInfo>(await InvokeAsync("status", cancellationToken), "status");

    public async Task<IReadOnlyList<PodInfo>> ListPodsAsync(CancellationToken cancellationToken = default) =>
        Deserialize<List<PodInfo>>(await InvokeAsync("list-pods", cancellationToken), "list-pods");

    public async Task<IReadOnlyList<AudioInfo>> ListAudioAsync(CancellationToken cancellationToken = default) =>
        Deserialize<List<AudioInfo>>(await InvokeAsync("list-audio", cancellationToken), "list-audio");

    public async Task<IReadOnlyList<FirmwareUpdateInfo>> ListFirmwareUpdatesAsync(CancellationToken cancellationToken = default) =>
        Deserialize<List<FirmwareUpdateInfo>>(await InvokeAsync("list-firmware-updates", cancellationToken), "list-firmware-updates");

    public async Task<PairStateInfo> PairStatusAsync(string serial, CancellationToken cancellationToken = default) =>
        Deserialize<PairStateInfo>(
            await InvokeAsync(CommandLine.Build("pair-status", ("serial", serial)), cancellationToken),
            "pair-status");

    /// <summary>
    /// <see cref="PairStatusAsync"/> for hydration, where a Pod that lost its pair between the list and this call is
    /// an ordinary race rather than a failure worth aborting the whole re-read for.
    /// </summary>
    public async Task<PairStateInfo?> TryPairStatusAsync(string serial, CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(CommandLine.Build("pair-status", ("serial", serial)), cancellationToken);
        return response.Status == CommandStatus.Ok
            ? Deserialize<PairStateInfo>(response.Data, "pair-status")
            : null;
    }

    /// <summary>
    /// The one pairing implementation (docs/nexus/06-pairing-ux.md §6), called identically from a Pod's Pairing tab and from a Sound Card's own
    /// detail page. An endpoint already claimed by another Pod is stolen here, not refused: Service's <c>pair</c>
    /// only clears *this* Pod's previous association, so the target's current owner is unpaired first. Not atomic —
    /// accepted for a local single-desktop tool, and the resulting broadcasts are authoritative regardless.
    /// </summary>
    public async Task PairAsync(string serial, string audioId, string? stealFromSerial = null, CancellationToken cancellationToken = default)
    {
        if (stealFromSerial is not null && !stealFromSerial.Equals(serial, StringComparison.OrdinalIgnoreCase))
        {
            await UnpairAsync(stealFromSerial, cancellationToken);
        }

        await InvokeAsync(CommandLine.Build("pair", ("serial", serial), ("endpoint", audioId)), cancellationToken);
    }

    public Task UnpairAsync(string serial, CancellationToken cancellationToken = default) =>
        InvokeAsync(CommandLine.Build("unpair", ("serial", serial)), cancellationToken);

    /// <summary>Renames a Pod. An empty <paramref name="name"/> clears the saved name (Service reads it as <c>""</c>).</summary>
    public Task SetPodNameAsync(string serial, string name, CancellationToken cancellationToken = default) =>
        InvokeAsync(CommandLine.Build("set-name", ("serial", serial), ("name", name)), cancellationToken);

    public Task SetAudioNameAsync(string audioId, string name, CancellationToken cancellationToken = default) =>
        InvokeAsync(CommandLine.Build("set-name", ("endpoint", audioId), ("name", name)), cancellationToken);

    public Task ForgetAsync(string serial, CancellationToken cancellationToken = default) =>
        InvokeAsync(CommandLine.Build("forget", ("serial", serial)), cancellationToken);

    /// <summary>Restarts the handshake on a connected Pod's link, recovering one that believes Service is gone (docs/service/14-open-items.md §14).</summary>
    public Task ReconnectPodAsync(string serial, CancellationToken cancellationToken = default) =>
        InvokeAsync(CommandLine.Build("reconnect-pod", ("serial", serial)), cancellationToken);

    /// <summary>
    /// Starts a firmware update from a file already staged (docs/nexus/11-updates.md §11). Service checks the image before touching the Pod and
    /// answers at once; the update then reports itself through <see cref="FirmwareUpdateChanged"/> and the Pod's status.
    /// </summary>
    public async Task<FirmwareUpdateInfo> UpdateFirmwareAsync(string serial, string path, string version, CancellationToken cancellationToken = default) =>
        Deserialize<FirmwareUpdateInfo>(
            await InvokeAsync(CommandLine.Build("update-firmware", ("serial", serial), ("path", path), ("version", version)), cancellationToken),
            "update-firmware");

    /// <summary>
    /// Takes the Pod-creation session for this connection, or reopens detection when it already holds it
    /// (docs/root/05-interoperability.md §5.8). Throws <see cref="NexusCommandException"/> with <see cref="CommandStatus.Conflict"/> while another
    /// connection holds it.
    /// </summary>
    public async Task<PodDetectionInfo> StartPodDetectionAsync(CancellationToken cancellationToken = default) =>
        Deserialize<PodDetectionInfo>(await InvokeAsync("start-pod-detection", cancellationToken), "start-pod-detection");

    public Task StopPodDetectionAsync(CancellationToken cancellationToken = default) => InvokeAsync("stop-pod-detection", cancellationToken);

    /// <summary>Erases a detected board and installs a staged image on it; reported like an update from there on.</summary>
    public async Task<FirmwareUpdateInfo> SetupPodAsync(string serial, string path, string version, CancellationToken cancellationToken = default) =>
        Deserialize<FirmwareUpdateInfo>(
            await InvokeAsync(CommandLine.Build("setup-pod", ("serial", serial), ("path", path), ("version", version)), cancellationToken),
            "setup-pod");

    /// <summary>Only while the update waits for the user to put the Pod into its loader (docs/service/23-pod-firmware-update.md §23.4).</summary>
    public Task CancelFirmwareUpdateAsync(string serial, CancellationToken cancellationToken = default) =>
        InvokeAsync(CommandLine.Build("cancel-firmware-update", ("serial", serial)), cancellationToken);

    public Task SetVolumeAsync(string serial, int level, CancellationToken cancellationToken = default) =>
        InvokeAsync(CommandLine.Build("set-volume", ("serial", serial), ("level", level.ToString())), cancellationToken);

    public Task SetMuteAsync(string serial, MuteRequest state, CancellationToken cancellationToken = default) =>
        InvokeAsync(
            CommandLine.Build("set-mute", ("serial", serial), ("state", state.ToString().ToLowerInvariant())),
            cancellationToken);

    public async Task<IReadOnlyList<SettingInfo>> GetSettingsAsync(CancellationToken cancellationToken = default) =>
        Deserialize<List<SettingInfo>>(await InvokeAsync("get-setting", cancellationToken), "get-setting");

    public async Task<SettingInfo> GetSettingAsync(string key, CancellationToken cancellationToken = default) =>
        Deserialize<SettingInfo>(await InvokeAsync(CommandLine.Build("get-setting", ("key", key)), cancellationToken), "get-setting");

    public async Task<SettingInfo> SetSettingAsync(string key, string value, CancellationToken cancellationToken = default) =>
        Deserialize<SettingInfo>(
            await InvokeAsync(CommandLine.Build("set-setting", ("key", key), ("value", value)), cancellationToken),
            "set-setting");

    public async Task<SettingInfo> ResetSettingAsync(string key, CancellationToken cancellationToken = default) =>
        Deserialize<SettingInfo>(await InvokeAsync(CommandLine.Build("reset-setting", ("key", key)), cancellationToken), "reset-setting");

    public async Task<IReadOnlyList<CommandInfo>> HelpAsync(CancellationToken cancellationToken = default) =>
        Deserialize<List<CommandInfo>>(await InvokeAsync("help", cancellationToken), "help");

    // ---- Diagnostics (docs/service/21-pipe-surface-audit.md §21) ------------------------------------------------------
    //
    // docs/nexus/05-screens.md §5.1 settled that these are reached for when a screen's own state looks wrong, not placed as a standing row
    // of buttons. They live here so a screen that decides it needs one has it; which screen, and when, is that
    // screen author's call.

    public async Task<HealthInfo> HealthAsync(CancellationToken cancellationToken = default) =>
        Deserialize<HealthInfo>(await InvokeAsync("health", cancellationToken), "health");

    /// <summary>
    /// Among other things, what build Service is (docs/nexus/07-release-variants.md §7.1): the way a Dev-Release Nexus can tell it is talking to a
    /// normal-release Service, and explain a Debug tab whose every action comes back <c>unknown-command</c>.
    /// </summary>
    public async Task<EnvironmentInfo> DescribeEnvironmentAsync(CancellationToken cancellationToken = default) =>
        Deserialize<EnvironmentInfo>(await InvokeAsync("describe-environment", cancellationToken), "describe-environment");

    /// <summary>USB devices Service saw and refused — the "I plugged it in and nothing happened" case (docs/nexus/05-screens.md §5.2).</summary>
    public async Task<IReadOnlyList<RejectedDeviceInfo>> ListRejectedAsync(CancellationToken cancellationToken = default) =>
        Deserialize<List<RejectedDeviceInfo>>(await InvokeAsync("list-rejected", cancellationToken), "list-rejected");

    /// <summary>Rescans one or both discovery sources. With neither flag set, Service rescans both.</summary>
    public async Task<IReadOnlyList<ReenumerateResultInfo>> ReEnumerateAsync(
        bool pods = false,
        bool audio = false,
        CancellationToken cancellationToken = default)
    {
        var command = "re-enumerate" + (pods ? " --pods" : string.Empty) + (audio ? " --audio" : string.Empty);
        return Deserialize<List<ReenumerateResultInfo>>(await InvokeAsync(command, cancellationToken), "re-enumerate");
    }

#if AURIS_DEV_TOOLS
    // ---- Dev-Release surface (docs/nexus/07-release-variants.md §7.2) -------------------------------------------------------------------------
    //
    // Compiled out of a Release build entirely, mirroring the identical gate on Service's side: these commands are
    // not declared in a normal-release Service either, so a normal Nexus has nothing to call and no way to call it.

    public Task ForceResyncAsync(string serial, CancellationToken cancellationToken = default) =>
        InvokeAsync(CommandLine.Build("force-resync", ("serial", serial)), cancellationToken);

    /// <summary>Drives a Pod as though the user had touched it — the Debug tab's injection controls.</summary>
    public Task InjectVolumeAsync(string serial, int level, CancellationToken cancellationToken = default) =>
        InvokeAsync(CommandLine.Build("inject-volume", ("serial", serial), ("level", level.ToString())), cancellationToken);

    /// <summary>Injection has no <c>toggle</c>: it stands in for a Pod reporting a state, not for asking for one.</summary>
    public Task InjectMuteAsync(string serial, bool muted, CancellationToken cancellationToken = default) =>
        InvokeAsync(CommandLine.Build("inject-mute", ("serial", serial), ("state", muted ? "on" : "off")), cancellationToken);

    /// <summary>
    /// This Pod's timing overrides (docs/service/19-per-pod-overrides.md §19), reported against the Pod's own compiled-in
    /// defaults. Service deliberately never correlates these with its own settings, so neither does Nexus.
    /// </summary>
    public async Task<IReadOnlyList<PodTunableInfo>> GetPodTunablesAsync(string serial, CancellationToken cancellationToken = default) =>
        Deserialize<List<PodTunableInfo>>(
            await InvokeAsync(CommandLine.Build("get-pod-tunable", ("serial", serial)), cancellationToken),
            "get-pod-tunable");

    public async Task<PodTunableInfo> SetPodTunableAsync(string serial, string key, string value, CancellationToken cancellationToken = default) =>
        Deserialize<PodTunableInfo>(
            await InvokeAsync(CommandLine.Build("set-pod-tunable", ("serial", serial), ("key", key), ("value", value)), cancellationToken),
            "set-pod-tunable");

    /// <summary>Resets one tunable, or every tunable for this Pod when <paramref name="key"/> is null.</summary>
    public Task ResetPodTunableAsync(string serial, string? key = null, CancellationToken cancellationToken = default) =>
        InvokeAsync(CommandLine.Build("reset-pod-tunable", ("serial", serial), ("key", key)), cancellationToken);

    /// <summary>Pod-scoped, so it belongs on the Debug tab beside injection rather than in Developer Tools (docs/nexus/07-release-variants.md §7.2).</summary>
    public Task DropPodAsync(string serial, CancellationToken cancellationToken = default) =>
        InvokeAsync(CommandLine.Build("drop-pod", ("serial", serial)), cancellationToken);

    /// <summary>Global, not Pod-scoped — Settings' Developer Tools category is its home (docs/nexus/07-release-variants.md §7.2).</summary>
    public Task SaveNowAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync("save-now", cancellationToken);

    public Task ReloadStateAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync("reload-state", cancellationToken);

    /// <summary>
    /// Subscribes this connection's trace stream (docs/nexus/07-release-variants.md §7.3): one Pod or <c>--all</c>, at one verbosity, after which the
    /// events below arrive until the subscription changes or the connection drops. There is no polling counterpart,
    /// and two terminals may watch the same Pod at different levels without interfering — Service filters delivery
    /// per session, so a subscription here is never exclusive.
    /// </summary>
    public async Task<TraceSubscriptionInfo> TraceAsync(
        string? serial,
        TraceLevel level = TraceLevel.Semantic,
        CancellationToken cancellationToken = default)
    {
        var target = serial is null ? "trace --all" : CommandLine.Build("trace", ("serial", serial));
        var command = $"{target} --level {level.ToString().ToLowerInvariant()}";
        return Deserialize<TraceSubscriptionInfo>(await InvokeAsync(command, cancellationToken), "trace");
    }

    public event Action<TraceFrameInfo>? TraceFrame;
    public event Action<TraceSummaryInfo>? TraceSummary;

    /// <summary>
    /// Trace lines this session could not be handed. Shown, never absorbed: paired with a summary's frame count it
    /// is what lets the terminal say "12 of 15 shown" instead of presenting a partial bracket as complete (docs/nexus/07-release-variants.md §7.3).
    /// </summary>
    public event Action<TraceDroppedInfo>? TraceDropped;
#endif

    /// <summary>
    /// Escape hatch for a raw command string (root CLAUDE.md §4.3's "same surface, different usage pattern"), and the seam a
    /// not-yet-typed command is reached through without inventing a parallel client.
    /// </summary>
    public async Task<PipeResponse> SendAsync(string command, CancellationToken cancellationToken = default)
    {
        var connection = _connection;
        if (connection is null || !connection.IsOpen)
        {
            throw new NexusConnectionLostException("Not connected to Auris Service.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        timeout.CancelAfter(Options.CommandTimeout);
        return await connection.SendAsync(command, timeout.Token);
    }

    private async Task<object?> InvokeAsync(string command, CancellationToken cancellationToken)
    {
        var response = await SendAsync(command, cancellationToken);
        if (response.Status != CommandStatus.Ok)
        {
            throw new NexusCommandException(command, response.Status, response.Message);
        }

        return response.Data;
    }

    /// <summary>
    /// <see cref="PipeResponse.Data"/> is <c>object?</c> on the wire; which shape it actually carries is a property
    /// of the command that produced it (docs/nexus/04-communication.md §4), so every typed method above names its own here.
    /// </summary>
    private static T Deserialize<T>(object? data, string command)
    {
        if (data is T typed)
        {
            return typed;
        }

        if (data is JsonElement element)
        {
            var value = element.Deserialize<T>(PipeProtocol.JsonOptions);
            if (value is not null)
            {
                return value;
            }
        }

        throw new InvalidOperationException($"'{command}' returned no {typeof(T).Name} payload.");
    }

    // ---- Event fan-out --------------------------------------------------------------------------------------

    private void OnEvent(PipeEvent @event)
    {
        lock (_bufferGate)
        {
            if (_hydrating)
            {
                _buffered.Add(@event);
                return;
            }
        }

        Dispatch(@event);
    }

    private void Dispatch(PipeEvent @event)
    {
        try
        {
            RawEvent?.Invoke(@event);
            switch (@event.Event)
            {
                case PipeEventNames.ServiceStatusChanged:
                    ServiceStatusChanged?.Invoke(Deserialize<ServiceStatusInfo>(@event.Data, @event.Event));
                    break;
                case PipeEventNames.ServiceStopping:
                    ServiceStopping?.Invoke();
                    break;
                case PipeEventNames.PodChanged:
                    PodChanged?.Invoke(Deserialize<PodInfo>(@event.Data, @event.Event));
                    break;
                case PipeEventNames.PodRemoved:
                    PodRemoved?.Invoke(Deserialize<RemovedInfo>(@event.Data, @event.Event).Id);
                    break;
                case PipeEventNames.AudioChanged:
                    AudioChanged?.Invoke(Deserialize<AudioInfo>(@event.Data, @event.Event));
                    break;
                case PipeEventNames.AudioRemoved:
                    AudioRemoved?.Invoke(Deserialize<RemovedInfo>(@event.Data, @event.Event).Id);
                    break;
                case PipeEventNames.SettingChanged:
                    SettingChanged?.Invoke(Deserialize<SettingInfo>(@event.Data, @event.Event));
                    break;
                case PipeEventNames.PairChanged:
                    PairChanged?.Invoke(Deserialize<PairStateInfo>(@event.Data, @event.Event));
                    break;
                case PipeEventNames.SourceHealthChanged:
                    SourceHealthChanged?.Invoke(Deserialize<DiscoverySourceInfo>(@event.Data, @event.Event));
                    break;
                case PipeEventNames.RejectedChanged:
                    RejectedChanged?.Invoke(Deserialize<List<RejectedDeviceInfo>>(@event.Data, @event.Event));
                    break;
                case PipeEventNames.FirmwareUpdateChanged:
                    FirmwareUpdateChanged?.Invoke(Deserialize<FirmwareUpdateInfo>(@event.Data, @event.Event));
                    break;
                case PipeEventNames.PodDetectionChanged:
                    PodDetectionChanged?.Invoke(Deserialize<PodDetectionInfo>(@event.Data, @event.Event));
                    break;
#if AURIS_DEV_TOOLS
                case PipeEventNames.TraceFrame:
                    TraceFrame?.Invoke(Deserialize<TraceFrameInfo>(@event.Data, @event.Event));
                    break;
                case PipeEventNames.TraceSummary:
                    TraceSummary?.Invoke(Deserialize<TraceSummaryInfo>(@event.Data, @event.Event));
                    break;
                case PipeEventNames.TraceDropped:
                    TraceDropped?.Invoke(Deserialize<TraceDroppedInfo>(@event.Data, @event.Event));
                    break;
#endif
                default:
                    _logger.LogDebug("Unhandled event '{Event}'", @event.Event);
                    break;
            }
        }
        catch (Exception ex)
        {
            // A malformed or unexpectedly-shaped event must never take the read loop down with it.
            _logger.LogWarning(ex, "Failed to handle event '{Event}'", @event.Event);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _shutdown.CancelAsync();

        // Taken atomically: the supervisor may be disposing a dropped connection at this very moment.
        if (Interlocked.Exchange(ref _connection, null) is { } connection)
        {
            await connection.DisposeAsync();
        }

        try
        {
            await _supervisor.WaitAsync(Options.StopWait);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
        }

        _connectionLock.Dispose();
        _shutdown.Dispose();
    }
}

/// <summary>The three values <c>set-mute --state</c> accepts (docs/service/15-implementation.md §15.4).</summary>
public enum MuteRequest
{
    On,
    Off,
    Toggle,
}
