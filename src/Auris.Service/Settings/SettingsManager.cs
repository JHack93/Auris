using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using Auris.Contracts.Pipe;
using Auris.Service.Common;
using Auris.Service.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog.Events;

namespace Auris.Service.Settings;

public static class LogVerbosityExtensions
{
    /// <summary>
    /// Single conversion to Serilog's own level enum, shared by every sink binder (docs/service/11-logging.md §11). <see cref="LogVerbosity"/> is
    /// declared in Auris.Contracts (shared with Nexus) with the same values as <see cref="LogEventLevel"/>, so this is
    /// a cast; <c>LogVerbosityTests</c> pins the alignment.
    /// </summary>
    public static LogEventLevel ToLogEventLevel(this LogVerbosity verbosity) => (LogEventLevel)verbosity;
}

/// <summary>Contents of <c>settings.json</c> (docs/service/03-macro-architecture.md §3.8). Grows as settings are added.</summary>
public sealed record ServiceSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public LogVerbosity LogVerbosity { get; init; } = LoggingSettings.DefaultVerbosity;

    /// <summary>
    /// Age, in days, after which a log file is deleted. Serilog's file sink can't change this live on its own; a
    /// change rebuilds it (see LogFileSinkBinder).
    /// </summary>
    public int LogRetentionDays { get; init; } = LoggingSettings.DefaultRetentionDays;

    /// <summary>Same live-apply note as <see cref="LogRetentionDays"/>.</summary>
    public int LogMaxFileSizeMb { get; init; } = LoggingSettings.DefaultMaxFileSizeMb;

    /// <summary>Threshold for the Windows Event Log channel (docs/service/11-logging.md §11); the sink is skipped entirely when the source isn't registered.</summary>
    public LogVerbosity EventLogVerbosity { get; init; } = LogVerbosity.Warning;

    /// <summary>Sliding timeout of echo suppression (docs/service/03-macro-architecture.md §3.6); applies to the next re-armed change bracket.</summary>
    public int ChangeTimeoutMs { get; init; } = 1500;

    /// <summary>
    /// Security control of docs/service/10-security.md §10.1 — reject pipe clients outside the active console session. Read in every build;
    /// chosen at install time (single-user/multi-user) and changeable over the pipe only in a dev build (docs/service/10-security.md §10.2).
    /// </summary>
    public bool RequireActiveConsoleSession { get; init; } = true;

    // Developer tunables (backlog D3, 2026-09-24): values that used to be constants, each default the figure the
    // constant had. Declared in every build like ChangeTimeoutMs — only their definitions are dev-only (docs/service/03-macro-architecture.md §3.8.1).
    // The ones marked "startup" are read once from ISettingsManager.Startup and need a restart; the rest are read at
    // the moment they are used.

    /// <summary>SCM wait hint for detaching every Pod at shutdown (docs/service/08-shutdown.md §8). Guessed, not measured.</summary>
    public int ShutdownPodDetachMs { get; init; } = 8000;

    /// <summary>SCM wait hint for the final <c>state.json</c> write (docs/service/08-shutdown.md §8).</summary>
    public int ShutdownPersistenceFlushMs { get; init; } = 3000;

    /// <summary>SCM wait hint for one discovery watcher's sources stopping (docs/service/08-shutdown.md §8).</summary>
    public int ShutdownWatcherStopMs { get; init; } = 3000;

    /// <summary>SCM wait hint for pipe sessions closing (docs/service/08-shutdown.md §8).</summary>
    public int ShutdownPipeSessionsMs { get; init; } = 3000;

    /// <summary>Startup. Outbound queue per pipe session (docs/service/03-macro-architecture.md §3.10); a full queue makes the writer wait.</summary>
    public int PipeSessionQueueCapacity { get; init; } = 1024;

    /// <summary>Bound on a closing pipe session's writer drain and on its final flush, each (docs/service/15-implementation.md §15.2).</summary>
    public int PipeSessionCloseTimeoutMs { get; init; } = 2000;

    /// <summary>Startup. Outbound frame queue per Pod; drops the oldest frame when full.</summary>
    public int PodSendQueueCapacity { get; init; } = 64;

    /// <summary>Bound on flushing a Pod's queued frames (e.g. <c>ServiceStopping</c>) when its session detaches.</summary>
    public int PodDetachDrainMs { get; init; } = 1000;

    /// <summary>Bound on each of a WinUSB transport's two close-drain waits.</summary>
    public int UsbCloseDrainMs { get; init; } = 2000;

    /// <summary>
    /// How long one Bulk OUT packet of a tunables transfer may wait for the Pod to take it (docs/root/05-interoperability.md §5.3). A live
    /// Pod takes one within a millisecond; this is patience against a stalled bus.
    /// </summary>
    public int PodBulkWriteTimeoutMs { get; init; } = 1000;

    /// <summary>
    /// How long a tunables transfer waits for each packet of the Pod's reply, from the last packet sent. Above the Pod's own
    /// receive timeout (500 ms), so a Pod that gave up has said nothing by the time this side gives up too.
    /// </summary>
    public int PodBulkReplyTimeoutMs { get; init; } = 1000;

    /// <summary>How long a debug-bridge connection may take to send its preamble (docs/service/09-debug-bridge.md §9).</summary>
    public int DebugBridgePreambleTimeoutMs { get; init; } = 5000;

    /// <summary>Entries <c>list-rejected</c> keeps, newest first (docs/service/21-pipe-surface-audit.md §21).</summary>
    public int RejectedDevicesCapacity { get; init; } = 64;

    /// <summary>
    /// Startup. How many device-tree levels the hardware-lineage walk climbs (docs/service/17-audio-endpoint-identity.md §17.3). A restart setting because the
    /// lineage is part of an endpoint's identity snapshot: changing it mid-run would describe new arrivals differently
    /// from the ones already reported.
    /// </summary>
    public int AudioLineageDepth { get; init; } = 4;

    /// <summary>Startup. Longest command line accepted from a pipe client (docs/service/10-security.md §10.4). Nexus reads replies unbounded, so only this side enforces a limit.</summary>
    public int PipeMaxLineBytes { get; init; } = PipeProtocol.MaxLineBytes;

    /// <summary>
    /// How long a Pod has to answer <c>EnterLoader</c> before the update falls back to the user's BOOT + RESET (docs/service/23-pod-firmware-update.md §23.4).
    /// The Pod acks once its updating screen is drawn, measured within a millisecond (docs/pod/10-firmware-update.md §10.2).
    /// </summary>
    public int FirmwareLoaderAckTimeoutMs { get; init; } = 2000;

    /// <summary>How long an update waits for the user to put the Pod into its loader by hand (docs/service/23-pod-firmware-update.md §23.4).</summary>
    public int FirmwareLoaderWaitTimeoutS { get; init; } = 300;

    /// <summary>From the reboot into a new image until it must have answered a handshake (docs/service/23-pod-firmware-update.md §23.1); ~2 s measured.</summary>
    public int FirmwareRestartTimeoutS { get; init; } = 30;

    /// <summary>How long a Pod-setup detection accepts new candidates before its window closes (docs/root/05-interoperability.md §5.8).</summary>
    public int PodDetectionTimeoutS { get; init; } = 120;

    /// <summary>
    /// The most a Pod setup's erase reads or erases in one loader command, in KB (docs/root/05-interoperability.md §5.8). Erasing runs
    /// at ~12 s/MB, so 256 KB is ~3 s against WinUSB's 10 s transfer timeout; 1 MB exceeded it on the Pod.
    /// </summary>
    public int PodSetupEraseBlockKb { get; init; } = 256;
}

public interface ISettingsManager
{
    /// <summary>Immutable snapshot, safe to read from any thread (passive configuration source role).</summary>
    ServiceSettings Current { get; }

    /// <summary>
    /// The settings as loaded when the service started, never replaced afterwards. A setting that requires a restart is
    /// read from here, so a saved change waits for the restart instead of taking effect half-way; <see cref="Current"/>
    /// already holds the saved value, and <c>get-setting</c> reports the difference as a pending restart.
    /// </summary>
    ServiceSettings Startup { get; }

    /// <summary>In-process notification raised after a change is applied and persisted.</summary>
    event Action<ServiceSettings>? Changed;

    bool TryGetDefinition(string key, out SettingDefinition definition);

    Task<IReadOnlyList<SettingInfo>> GetAsync(string? key, CancellationToken cancellationToken);

    Task<SettingInfo> SetAsync(string key, string value, CancellationToken cancellationToken);

    /// <summary>Restores one setting to its <see cref="ServiceSettings"/> record default (docs/service/03-macro-architecture.md §3.8.1).</summary>
    Task<SettingInfo> ResetAsync(string key, CancellationToken cancellationToken);
}

/// <summary>How a setting's value is validated (mirrors <c>CommandOptionType</c>, src/Auris.Service/Commands) — the
/// same small vocabulary, applied here to runtime settings instead of pipe command options.</summary>
public enum SettingValueType
{
    String,
    Number,
    Choice,
}

/// <summary>
/// One runtime setting. <see cref="Category"/> groups it for display (docs/root/05-interoperability.md §5.2); the default shown to a
/// client is always <c>Read(new ServiceSettings())</c> — one source of truth (the record's own property initializers),
/// never duplicated here. A setting only a developer may change is not marked as such, it is simply not declared
/// outside a Dev-Release build (docs/service/18-release-variants.md §18.1).
/// </summary>
public sealed record SettingDefinition(
    string Key,
    string Description,
    SettingCategory Category,
    SettingValueType Type,
    Func<ServiceSettings, string> Read,
    Func<ServiceSettings, string, ServiceSettings?> TryApply,
    IReadOnlyList<string>? AllowedValues = null,
    double? Min = null,
    double? Max = null,
    bool RequiresRestart = false,
    bool IsDeveloperTool = false,
    SettingScope? Scope = null);

/// <summary>Owns service configuration with its own serialized mailbox (docs/service/03-macro-architecture.md §3.8, docs/service/04-concurrency.md §4).</summary>
public sealed class SettingsManager : BackgroundService, ISettingsManager
{
    private static readonly JsonSerializerOptions FileJsonOptions = new(PipeProtocol.JsonOptions) { WriteIndented = true };

    private static readonly Dictionary<string, SettingDefinition> Definitions = new SettingDefinition[]
    {
        // docs/service/03-macro-architecture.md §3.8.1: the two logging settings a user sees. Keys, ranges, defaults and wording are shared with Nexus
        // (Auris.Contracts LoggingSettings), which shows each as one row and mirrors the value into its own log.
        new(
            LoggingSettings.VerbosityKey,
            LoggingSettings.VerbosityDescription,
            SettingCategory.Logging,
            SettingValueType.Choice,
            s => LoggingSettings.Format(s.LogVerbosity),
            (s, v) => LoggingSettings.TryParseVerbosity(v, out var level) ? s with { LogVerbosity = level } : null,
            AllowedValues: LoggingSettings.VerbosityNames),
        new(
            LoggingSettings.RetentionDaysKey,
            LoggingSettings.RetentionDaysDescription,
            SettingCategory.Logging,
            SettingValueType.Number,
            s => s.LogRetentionDays.ToString(CultureInfo.InvariantCulture),
            (s, v) => LoggingSettings.TryParseRetentionDays(v, out var days) ? s with { LogRetentionDays = days } : null,
            Min: LoggingSettings.MinRetentionDays,
            Max: LoggingSettings.MaxRetentionDays),
#if AURIS_DEV_TOOLS
        // The deeper logging knobs are developer settings (2026-09-23): still under Logging, where a developer looks
        // for them, but declared only in a build that carries the developer surface and flagged so a client styles
        // them as such. As with change-timeout-ms below, the value itself applies in every build — a normal release
        // simply runs on the shipped default with no way to reach it.
        new(
            LoggingSettings.MaxFileSizeKey,
            LoggingSettings.MaxFileSizeDescription,
            SettingCategory.Logging,
            SettingValueType.Number,
            s => s.LogMaxFileSizeMb.ToString(CultureInfo.InvariantCulture),
            (s, v) => LoggingSettings.TryParseMaxFileSizeMb(v, out var mb) ? s with { LogMaxFileSizeMb = mb } : null,
            Min: LoggingSettings.MinMaxFileSizeMb,
            Max: LoggingSettings.MaxMaxFileSizeMb,
            IsDeveloperTool: true),
        new(
            "event-log-verbosity",
            "Minimum level written to the Windows Event Log, when its source is registered.",
            SettingCategory.Logging,
            SettingValueType.Choice,
            s => LoggingSettings.Format(s.EventLogVerbosity),
            (s, v) => LoggingSettings.TryParseVerbosity(v, out var level) ? s with { EventLogVerbosity = level } : null,
            AllowedValues: LoggingSettings.VerbosityNames,
            IsDeveloperTool: true),

        // docs/service/18-release-variants.md §18.2: one of Service's *own* calibrations. The shipped default is the fine-tuned figure a normal
        // installation runs on and never needs to touch, so the definition — and with it the ability to read or
        // change it over the pipe — exists only in a build that carries the developer surface. The value itself
        // lives in ServiceSettings unconditionally; it is being *editable* that is the dev-only part.
        new(
            "change-timeout-ms",
            "Sliding timeout of echo suppression during a Pod-driven drag or tap.",
            SettingCategory.Developer,
            SettingValueType.Number,
            s => s.ChangeTimeoutMs.ToString(CultureInfo.InvariantCulture),
            (s, v) => TryParseInRange(v, 100, 30_000, out var ms) ? s with { ChangeTimeoutMs = ms } : null,
            Min: 100,
            Max: 30_000,
            IsDeveloperTool: true,
            Scope: SettingScope.PodService),
        // docs/service/10-security.md §10.2: baked at install time in a normal release and not reachable over the pipe there. The value is read
        // live by ActiveConsoleSessionAuthorizer in *every* build — only this definition, and with it the
        // get-setting/set-setting path, is dev-only. What makes that a real boundary rather than a cosmetic one is
        // settings.json's own ACL (docs/service/10-security.md §10.5): admin-write-only, so the pipe was the only way a normal user could have
        // reached it. Note that in a dev build `reset-setting` restores the record default, not the installed value.
        new(
            "require-active-console-session",
            "Reject pipe clients that are not in the active console session.",
            SettingCategory.Developer,
            SettingValueType.Choice,
            s => s.RequireActiveConsoleSession ? "true" : "false",
            (s, v) => bool.TryParse(v, out var enabled) ? s with { RequireActiveConsoleSession = enabled } : null,
            AllowedValues: ["true", "false"],
            IsDeveloperTool: true,
            Scope: SettingScope.NexusService),

        // Backlog D3 (2026-09-24): protocol and architectural values that used to be constants. Timings read at the
        // moment of use apply live; capacities and identity-shaping values are read from ISettingsManager.Startup and
        // apply after a restart, so nothing changes under a running component.
        Tunable("shutdown-pod-detach-ms", SettingScope.Service, "Stop-time budget reported to Windows for detaching every Pod.",
            s => s.ShutdownPodDetachMs, (s, v) => s with { ShutdownPodDetachMs = v }, 500, 60_000),
        Tunable("shutdown-persistence-flush-ms", SettingScope.Service, "Stop-time budget reported to Windows for the final state write.",
            s => s.ShutdownPersistenceFlushMs, (s, v) => s with { ShutdownPersistenceFlushMs = v }, 500, 60_000),
        Tunable("shutdown-watcher-stop-ms", SettingScope.Service, "Stop-time budget reported to Windows for each discovery watcher.",
            s => s.ShutdownWatcherStopMs, (s, v) => s with { ShutdownWatcherStopMs = v }, 500, 60_000),
        Tunable("shutdown-pipe-sessions-ms", SettingScope.Service, "Stop-time budget reported to Windows for closing pipe sessions.",
            s => s.ShutdownPipeSessionsMs, (s, v) => s with { ShutdownPipeSessionsMs = v }, 500, 60_000),
        Tunable("pipe-session-queue-capacity", SettingScope.NexusService, "Outbound messages queued per pipe client before the writer waits.",
            s => s.PipeSessionQueueCapacity, (s, v) => s with { PipeSessionQueueCapacity = v }, 64, 65_536, requiresRestart: true),
        Tunable("pipe-session-close-timeout-ms", SettingScope.NexusService, "Bound on a closing pipe session's drain and on its final flush.",
            s => s.PipeSessionCloseTimeoutMs, (s, v) => s with { PipeSessionCloseTimeoutMs = v }, 100, 30_000),
        Tunable("pod-send-queue-capacity", SettingScope.PodService, "Frames queued per Pod before the oldest is dropped.",
            s => s.PodSendQueueCapacity, (s, v) => s with { PodSendQueueCapacity = v }, 8, 1024, requiresRestart: true),
        Tunable("pod-detach-drain-ms", SettingScope.PodService, "Bound on flushing a Pod's queued frames when its session detaches.",
            s => s.PodDetachDrainMs, (s, v) => s with { PodDetachDrainMs = v }, 100, 10_000),
        Tunable("usb-close-drain-ms", SettingScope.PodService, "Bound on each of a USB Pod connection's two close-drain waits.",
            s => s.UsbCloseDrainMs, (s, v) => s with { UsbCloseDrainMs = v }, 100, 10_000),
        // docs/root/05-interoperability.md §5.3: the tunables transfer's two waits on this side.
        Tunable("pod-bulk-write-timeout-ms", SettingScope.PodService, "How long the Pod may take to accept each packet of a tunables transfer.",
            s => s.PodBulkWriteTimeoutMs, (s, v) => s with { PodBulkWriteTimeoutMs = v }, 100, 10_000),
        Tunable("pod-bulk-reply-timeout-ms", SettingScope.PodService, "How long to wait for each packet of the Pod's answer to a tunables transfer.",
            s => s.PodBulkReplyTimeoutMs, (s, v) => s with { PodBulkReplyTimeoutMs = v }, 100, 10_000),
        Tunable("rejected-devices-capacity", SettingScope.Service, "Refused USB devices remembered for list-rejected.",
            s => s.RejectedDevicesCapacity, (s, v) => s with { RejectedDevicesCapacity = v }, 8, 1024),
        Tunable("audio-lineage-depth", SettingScope.Service, "Device-tree levels climbed to find an audio endpoint's hardware.",
            s => s.AudioLineageDepth, (s, v) => s with { AudioLineageDepth = v }, 1, 16, requiresRestart: true),
        Tunable("pipe-max-line-bytes", SettingScope.NexusService, "Longest command line accepted from a pipe client, in bytes.",
            s => s.PipeMaxLineBytes, (s, v) => s with { PipeMaxLineBytes = v }, 1024, 1024 * 1024, requiresRestart: true),
        // docs/service/23-pod-firmware-update.md §23: the firmware update's three waits.
        Tunable("firmware-loader-ack-timeout-ms", SettingScope.PodService, "How long a Pod has to answer the request to enter its loader.",
            s => s.FirmwareLoaderAckTimeoutMs, (s, v) => s with { FirmwareLoaderAckTimeoutMs = v }, 200, 30_000),
        Tunable("firmware-loader-wait-timeout-s", SettingScope.PodService, "How long an update waits for the Pod to be put into its loader by hand, in seconds.",
            s => s.FirmwareLoaderWaitTimeoutS, (s, v) => s with { FirmwareLoaderWaitTimeoutS = v }, 10, 3600),
        Tunable("firmware-restart-timeout-s", SettingScope.PodService, "How long new firmware has to start and answer after an update, in seconds.",
            s => s.FirmwareRestartTimeoutS, (s, v) => s with { FirmwareRestartTimeoutS = v }, 5, 600),
        // docs/root/05-interoperability.md §5.8: Pod setup.
        Tunable("pod-detection-timeout-s", SettingScope.PodService, "How long Pod-setup detection lists newly found boards, in seconds.",
            s => s.PodDetectionTimeoutS, (s, v) => s with { PodDetectionTimeoutS = v }, 10, 3600),
        Tunable("pod-setup-erase-block-kb", SettingScope.PodService, "The most a Pod setup erases in one loader command, in KB (rounded down to 4 KB sectors).",
            s => s.PodSetupEraseBlockKb, (s, v) => s with { PodSetupEraseBlockKb = v }, 4, 1024),
#if AURIS_DEBUG_BRIDGE
        Tunable("debug-bridge-preamble-timeout-ms", SettingScope.PodService, "How long a Virtual Pod connection may take to identify itself.",
            s => s.DebugBridgePreambleTimeoutMs, (s, v) => s with { DebugBridgePreambleTimeoutMs = v }, 100, 60_000),
#endif
#endif
    }.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);

    private static SettingDefinition Tunable(
        string key,
        SettingScope scope,
        string description,
        Func<ServiceSettings, int> read,
        Func<ServiceSettings, int, ServiceSettings> apply,
        int min,
        int max,
        bool requiresRestart = false) => new(
            key,
            description,
            SettingCategory.Developer,
            SettingValueType.Number,
            s => read(s).ToString(CultureInfo.InvariantCulture),
            (s, v) => TryParseInRange(v, min, max, out var parsed) ? apply(s, parsed) : null,
            Min: min,
            Max: max,
            RequiresRestart: requiresRestart,
            IsDeveloperTool: true,
            Scope: scope);

    private static bool TryParseInRange(string value, int min, int max, out int result)
    {
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result) && result >= min && result <= max)
        {
            return true;
        }

        result = 0;
        return false;
    }

    private readonly Channel<Func<Task>> _mailbox = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly AurisPaths _paths;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SettingsManager> _logger;
    private volatile ServiceSettings _current = new();
    private volatile ServiceSettings _startup = new();

    public SettingsManager(AurisPaths paths, TimeProvider timeProvider, ILogger<SettingsManager> logger)
    {
        _paths = paths;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public ServiceSettings Current => _current;

    public ServiceSettings Startup => _startup;

    public event Action<ServiceSettings>? Changed;

    public bool TryGetDefinition(string key, out SettingDefinition definition) =>
        Definitions.TryGetValue(key, out definition!);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        _current = await LoadAsync(cancellationToken);
        _startup = _current;
        Changed?.Invoke(_current);
        await base.StartAsync(cancellationToken);
    }

    public Task<IReadOnlyList<SettingInfo>> GetAsync(string? key, CancellationToken cancellationToken) =>
        Enqueue<IReadOnlyList<SettingInfo>>(() =>
        {
            if (key is null)
            {
                return Task.FromResult<IReadOnlyList<SettingInfo>>(Definitions.Values.Select(d => ToInfo(d, _current)).ToArray());
            }

            return Definitions.TryGetValue(key, out var definition)
                ? Task.FromResult<IReadOnlyList<SettingInfo>>([ToInfo(definition, _current)])
                : throw new KeyNotFoundException($"Unknown setting '{key}'.");
        });

    public Task<SettingInfo> SetAsync(string key, string value, CancellationToken cancellationToken) =>
        Enqueue(async () =>
        {
            if (!Definitions.TryGetValue(key, out var definition))
            {
                throw new KeyNotFoundException($"Unknown setting '{key}'.");
            }

            var updated = definition.TryApply(_current, value)
                ?? throw new ArgumentException($"Invalid value '{value}' for {definition.Key}. Must be {DescribeConstraint(definition)}.");

            await AtomicFile.WriteAllTextAsync(_paths.SettingsFile, JsonSerializer.Serialize(updated, FileJsonOptions), cancellationToken);
            _current = updated;
            _logger.LogInformation("Setting {Key} changed to {Value}", definition.Key, definition.Read(updated));
            Changed?.Invoke(updated);
            return ToInfo(definition, updated);
        });

    public Task<SettingInfo> ResetAsync(string key, CancellationToken cancellationToken) =>
        Enqueue(async () =>
        {
            if (!Definitions.TryGetValue(key, out var definition))
            {
                throw new KeyNotFoundException($"Unknown setting '{key}'.");
            }

            // The record's own property initializer is the one source of truth for "the default" (never duplicated
            // in the definition itself), so resetting is just re-applying that default value through the normal path.
            var defaultValue = definition.Read(new ServiceSettings());
            var updated = definition.TryApply(_current, defaultValue)!; // a default always validates against its own definition

            await AtomicFile.WriteAllTextAsync(_paths.SettingsFile, JsonSerializer.Serialize(updated, FileJsonOptions), cancellationToken);
            _current = updated;
            _logger.LogInformation("Setting {Key} reset to default {Value}", definition.Key, defaultValue);
            Changed?.Invoke(updated);
            return ToInfo(definition, updated);
        });

    private static string DescribeConstraint(SettingDefinition definition) => definition.Type switch
    {
        SettingValueType.Choice => $"one of: {string.Join(", ", definition.AllowedValues ?? [])}",
        SettingValueType.Number => $"a number between {definition.Min} and {definition.Max}",
        _ => "a valid value",
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var work in _mailbox.Reader.ReadAllAsync(stoppingToken))
            {
                await work();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private Task<T> Enqueue<T>(Func<Task<T>> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = _mailbox.Writer.TryWrite(async () =>
        {
            try
            {
                tcs.TrySetResult(await work());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        if (!accepted)
        {
            tcs.TrySetException(new ObjectDisposedException(nameof(SettingsManager)));
        }

        return tcs.Task;
    }

    private async Task<ServiceSettings> LoadAsync(CancellationToken cancellationToken)
    {
        var path = _paths.SettingsFile;
        if (!File.Exists(path))
        {
            return new ServiceSettings();
        }

        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<ServiceSettings>(stream, FileJsonOptions, cancellationToken) ?? new ServiceSettings();
        }
        catch (JsonException ex)
        {
            var quarantined = AtomicFile.Quarantine(path, _timeProvider);
            _logger.LogError(ex, "settings.json is unreadable; moved to {QuarantinePath}, using defaults", quarantined);
            return new ServiceSettings();
        }
    }

    private SettingInfo ToInfo(SettingDefinition definition, ServiceSettings settings)
    {
        var value = definition.Read(settings);
        var running = definition.Read(_startup);
        return new(
            definition.Key,
            value,
            definition.Read(new ServiceSettings()),
            definition.Description,
            definition.Category,
            SettingOwner.Service,
            definition.Type.ToString().ToLowerInvariant(),
            definition.AllowedValues,
            definition.Min,
            definition.Max,
            definition.RequiresRestart,
            definition.IsDeveloperTool,
            RunningValue: definition.RequiresRestart && running != value ? running : null,
            Scope: definition.Scope);
    }
}
