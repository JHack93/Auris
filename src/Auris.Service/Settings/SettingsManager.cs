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
    /// Single conversion to Serilog's own level enum, shared by every sink binder (§11). <see cref="LogVerbosity"/> is
    /// declared in Auris.Contracts (shared with Nexus) with the same values as <see cref="LogEventLevel"/>, so this is
    /// a cast; <c>LogVerbosityTests</c> pins the alignment.
    /// </summary>
    public static LogEventLevel ToLogEventLevel(this LogVerbosity verbosity) => (LogEventLevel)verbosity;
}

/// <summary>Contents of <c>settings.json</c> (src/Auris.Service/CLAUDE.md §3.8). Grows as settings are added.</summary>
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

    /// <summary>Threshold for the Windows Event Log channel (§11); the sink is skipped entirely when the source isn't registered.</summary>
    public LogVerbosity EventLogVerbosity { get; init; } = LogVerbosity.Warning;

    /// <summary>Sliding timeout of echo suppression (§3.6); applies to the next re-armed change bracket.</summary>
    public int ChangeTimeoutMs { get; init; } = 1500;

    /// <summary>
    /// Security control of §10.1 — reject pipe clients outside the active console session. Read in every build;
    /// chosen at install time (single-user/multi-user) and changeable over the pipe only in a dev build (§10.2).
    /// </summary>
    public bool RequireActiveConsoleSession { get; init; } = true;
}

public interface ISettingsManager
{
    /// <summary>Immutable snapshot, safe to read from any thread (passive configuration source role).</summary>
    ServiceSettings Current { get; }

    /// <summary>In-process notification raised after a change is applied and persisted.</summary>
    event Action<ServiceSettings>? Changed;

    bool TryGetDefinition(string key, out SettingDefinition definition);

    Task<IReadOnlyList<SettingInfo>> GetAsync(string? key, CancellationToken cancellationToken);

    Task<SettingInfo> SetAsync(string key, string value, CancellationToken cancellationToken);

    /// <summary>Restores one setting to its <see cref="ServiceSettings"/> record default (§3.8.1).</summary>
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
/// One runtime setting. <see cref="Category"/> groups it for display (root CLAUDE.md §5.2); the default shown to a
/// client is always <c>Read(new ServiceSettings())</c> — one source of truth (the record's own property initializers),
/// never duplicated here. A setting only a developer may change is not marked as such, it is simply not declared
/// outside a Dev-Release build (§18.1).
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
    bool IsDeveloperTool = false);

/// <summary>Owns service configuration with its own serialized mailbox (§3.8, §4).</summary>
public sealed class SettingsManager : BackgroundService, ISettingsManager
{
    private static readonly JsonSerializerOptions FileJsonOptions = new(PipeProtocol.JsonOptions) { WriteIndented = true };

    private static readonly Dictionary<string, SettingDefinition> Definitions = new SettingDefinition[]
    {
        // §3.8.1: the two logging settings a user sees. Keys, ranges, defaults and wording are shared with Nexus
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

        // §18.2: one of Service's *own* calibrations. The shipped default is the fine-tuned figure a normal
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
            IsDeveloperTool: true),
        // §10.2: baked at install time in a normal release and not reachable over the pipe there. The value is read
        // live by ActiveConsoleSessionAuthorizer in *every* build — only this definition, and with it the
        // get-setting/set-setting path, is dev-only. What makes that a real boundary rather than a cosmetic one is
        // settings.json's own ACL (§10.5): admin-write-only, so the pipe was the only way a normal user could have
        // reached it. Note that in a dev build `reset-setting` restores the record default, not the installed value.
        new(
            "require-active-console-session",
            "Reject pipe clients that are not in the active console session.",
            SettingCategory.Developer,
            SettingValueType.Choice,
            s => s.RequireActiveConsoleSession ? "true" : "false",
            (s, v) => bool.TryParse(v, out var enabled) ? s with { RequireActiveConsoleSession = enabled } : null,
            AllowedValues: ["true", "false"],
            IsDeveloperTool: true),
#endif
    }.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);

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

    public SettingsManager(AurisPaths paths, TimeProvider timeProvider, ILogger<SettingsManager> logger)
    {
        _paths = paths;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public ServiceSettings Current => _current;

    public event Action<ServiceSettings>? Changed;

    public bool TryGetDefinition(string key, out SettingDefinition definition) =>
        Definitions.TryGetValue(key, out definition!);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        _current = await LoadAsync(cancellationToken);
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

    private static SettingInfo ToInfo(SettingDefinition definition, ServiceSettings settings) =>
        new(
            definition.Key,
            definition.Read(settings),
            definition.Read(new ServiceSettings()),
            definition.Description,
            definition.Category,
            SettingOwner.Service,
            definition.Type.ToString().ToLowerInvariant(),
            definition.AllowedValues,
            definition.Min,
            definition.Max,
            definition.RequiresRestart,
            definition.IsDeveloperTool);
}
