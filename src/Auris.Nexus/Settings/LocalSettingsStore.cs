using System.Globalization;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Settings;

/// <summary>
/// Nexus's own settings file at <c>%LocalAppData%\Auris\Nexus\settings.json</c> (docs/nexus/10-settings-logs.md §10) —
/// Local rather than Roaming, because window geometry and which physical Pods are around belong to this machine.
/// On disk it is a flat key→value map: the metadata around each key lives in <see cref="LocalSettingsCatalog"/>, so
/// a default that changes in a later build takes effect instead of being frozen into every existing install's file.
/// </summary>
public sealed class LocalSettingsStore(string filePath, ILogger<LocalSettingsStore> logger)
{
    private static readonly JsonSerializerOptions FileOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The values as loaded at startup, never updated afterwards. A restart-required setting is applied from these by
    /// whoever reads it at startup; comparing them with <see cref="_values"/> is how a pending restart is reported,
    /// exactly as Service reports its own (<see cref="SettingInfo.RunningValue"/>).
    /// </summary>
    private Dictionary<string, string> _startup = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// <c>Nexus.Debug</c> for a Debug build (docs/nexus/03-lifecycle.md §3.6), so running one never rewrites the installed Nexus's preferences.
    /// </summary>
    public static string DefaultFilePath { get; } = Path.Combine(Hosting.BuildIdentity.LocalFolder, "settings.json");

    public string FilePath { get; } = filePath;

    public event Action<SettingInfo>? SettingChanged;

    /// <summary>Raised after <see cref="LoadAsync"/> — with or without a file — so a consumer applies the loaded values once.</summary>
    public event Action? Loaded;

    /// <summary>Every local setting as the Settings screen sees it: catalog metadata with the stored value applied.</summary>
    public IReadOnlyList<SettingInfo> All()
    {
        lock (_gate)
        {
            return LocalSettingsCatalog.Defaults
                .Select(setting =>
                {
                    var value = _values.GetValueOrDefault(setting.Key, setting.Default);
                    var running = _startup.GetValueOrDefault(setting.Key, setting.Default);
                    return setting with
                    {
                        Value = value,
                        RunningValue = setting.RequiresRestart && running != value ? running : null,
                    };
                })
                .ToList();
        }
    }

    public string Get(string key) =>
        All().FirstOrDefault(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Value
        ?? throw new KeyNotFoundException($"No local setting '{key}'.");

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        var definition = LocalSettingsCatalog.Defaults.FirstOrDefault(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"No local setting '{key}'.");

        if (definition.AllowedValues is { Count: > 0 } allowed && !allowed.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"'{value}' is not one of: {string.Join(", ", allowed)}.", nameof(value));
        }

        if (definition is { Min: { } min, Max: { } max })
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                throw new ArgumentException($"'{key}' takes a number.", nameof(value));
            }

            if (number < min || number > max)
            {
                throw new ArgumentOutOfRangeException(nameof(value), number, $"'{key}' must be between {min} and {max}.");
            }
        }

        lock (_gate)
        {
            _values[key] = value;
        }

        await SaveAsync(cancellationToken);
        SettingChanged?.Invoke(definition with { Value = value });
    }

    public Task ResetAsync(string key, CancellationToken cancellationToken = default)
    {
        var definition = LocalSettingsCatalog.Defaults.FirstOrDefault(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"No local setting '{key}'.");

        return SetAsync(key, definition.Default, cancellationToken);
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await ReadAsync(cancellationToken);
        lock (_gate)
        {
            _startup = new Dictionary<string, string>(_values, StringComparer.OrdinalIgnoreCase);
        }

        IsLoaded = true;
        Loaded?.Invoke();
    }

    /// <summary>
    /// One stored value read straight from the file, for what must be decided before the store is loaded — the UI
    /// language and the splash's theme (docs/nexus/03-lifecycle.md §3.3). Null when the file or the key is missing or unreadable:
    /// the store reports an unreadable file itself when it loads, so here it only means "no choice made".
    /// </summary>
    public static string? Peek(string filePath, string key)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                return null;
            }

            var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(filePath));
            return stored?.FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>True once <see cref="LoadAsync"/> has run, for a consumer created after <see cref="Loaded"/> was raised.</summary>
    public bool IsLoaded { get; private set; }

    private async Task ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(FilePath))
        {
            logger.LogDebug("No local settings file at {Path}; using defaults", FilePath);
            return;
        }

        try
        {
            await using var stream = File.OpenRead(FilePath);
            var stored = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(stream, FileOptions, cancellationToken);
            lock (_gate)
            {
                _values.Clear();
                foreach (var (key, value) in stored ?? [])
                {
                    // An unknown key is a setting a newer build wrote, or one this build dropped: kept out of the
                    // in-memory view, and (because saving rewrites from this view) dropped from the file too.
                    if (LocalSettingsCatalog.Defaults.Any(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    {
                        _values[key] = value;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Preferences, not state: a corrupt file is worth a warning and the defaults, never a failed startup.
            logger.LogWarning(ex, "Could not read {Path}; falling back to defaults", FilePath);
        }
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        // One save at a time: two callers can set at once (a mirrored setting is set by the Settings page and by the
        // mirror's setting-changed push), and both would write the same temporary file.
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            // Copied inside the gate, so the last save to finish always writes the latest values.
            Dictionary<string, string> copy;
            lock (_gate)
            {
                copy = new Dictionary<string, string>(_values, StringComparer.OrdinalIgnoreCase);
            }

            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Write-then-replace: a settings file half-written by a crash or a power loss is worse than a stale one.
            var temporary = FilePath + ".tmp";
            await using (var stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, copy, FileOptions, cancellationToken);
            }

            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            _saveGate.Release();
        }
    }
}
