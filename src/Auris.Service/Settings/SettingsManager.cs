using System.Text.Json;
using System.Threading.Channels;
using Auris.Contracts.Pipe;
using Auris.Service.Common;
using Auris.Service.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Settings;

public enum LogVerbosity
{
    Verbose,
    Debug,
    Information,
    Warning,
    Error,
    Fatal,
}

/// <summary>Contents of <c>settings.json</c> (src/Auris.Service/CLAUDE.md §3.8). Grows as settings are added.</summary>
public sealed record ServiceSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public LogVerbosity LogVerbosity { get; init; } = LogVerbosity.Information;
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
}

/// <summary>
/// One runtime setting. <see cref="RequiresElevation"/> is per setting because which settings need the privileged
/// gate is still open (§14) — the router already enforces whatever each definition says.
/// </summary>
public sealed record SettingDefinition(
    string Key,
    string Description,
    IReadOnlyList<string> AllowedValues,
    bool RequiresElevation,
    Func<ServiceSettings, string> Read,
    Func<ServiceSettings, string, ServiceSettings?> TryApply);

/// <summary>Owns service configuration with its own serialized mailbox (§3.8, §4).</summary>
public sealed class SettingsManager : BackgroundService, ISettingsManager
{
    private static readonly JsonSerializerOptions FileJsonOptions = new(PipeProtocol.JsonOptions) { WriteIndented = true };

    private static readonly Dictionary<string, SettingDefinition> Definitions = new SettingDefinition[]
    {
        new(
            "log-verbosity",
            "Minimum level written to the rotating file log.",
            Enum.GetNames<LogVerbosity>().Select(n => n.ToLowerInvariant()).ToArray(),
            RequiresElevation: false,
            s => s.LogVerbosity.ToString().ToLowerInvariant(),
            (s, v) => Enum.TryParse<LogVerbosity>(v, ignoreCase: true, out var level) && Enum.IsDefined(level) && !int.TryParse(v, out _)
                ? s with { LogVerbosity = level }
                : null),
    }.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);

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
                ?? throw new ArgumentException($"Invalid value '{value}' for {definition.Key}. Allowed: {string.Join(", ", definition.AllowedValues)}.");

            await AtomicFile.WriteAllTextAsync(_paths.SettingsFile, JsonSerializer.Serialize(updated, FileJsonOptions), cancellationToken);
            _current = updated;
            _logger.LogInformation("Setting {Key} changed to {Value}", definition.Key, definition.Read(updated));
            Changed?.Invoke(updated);
            return ToInfo(definition, updated);
        });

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
        new(definition.Key, definition.Read(settings), definition.Description, definition.AllowedValues, definition.RequiresElevation);
}
