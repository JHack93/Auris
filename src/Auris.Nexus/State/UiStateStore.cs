using System.Text.Json;
using System.Text.Json.Serialization;
using Auris.Nexus.Hosting;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.State;

/// <summary>
/// Where the windows were left, at <c>%LocalAppData%\Auris\Nexus\ui-state.json</c> (src/Auris.Nexus/CLAUDE.md §10) —
/// remembered state, not settings: never shown on the Settings page, never a value the user types. Kept apart from the
/// settings file so that one holds only what a user chooses. An unreadable file means defaults, silently; a write
/// failure is logged and forgotten — neither is ever a reason to fail or interrupt anything.
/// </summary>
public sealed class UiStateStore(string filePath, ILogger<UiStateStore> logger)
{
    private static readonly JsonSerializerOptions FileOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private SavedUiState _current = new();

    /// <summary><c>Nexus.Debug</c> for a Debug build (§3.6), beside that build's settings file.</summary>
    public static string DefaultFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Auris",
        "Nexus" + BuildIdentity.InstanceSuffix,
        "ui-state.json");

    public string FilePath { get; } = filePath;

    public SavedUiState Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(FilePath))
        {
            return;
        }

        try
        {
            await using var stream = File.OpenRead(FilePath);
            var stored = await JsonSerializer.DeserializeAsync<SavedUiState>(stream, FileOptions, cancellationToken);
            lock (_gate)
            {
                _current = stored ?? new SavedUiState();
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            logger.LogDebug(ex, "Could not read {Path}; windows open at their defaults", FilePath);
        }
    }

    /// <summary>Applies <paramref name="change"/> and writes the file if anything actually changed. Never throws.</summary>
    public async Task UpdateAsync(Func<SavedUiState, SavedUiState> change)
    {
        SavedUiState updated;
        lock (_gate)
        {
            updated = change(_current);
            if (updated == _current)
            {
                return;
            }

            _current = updated;
        }

        // One writer at a time: saves come from several UI events, and two of them sharing the temporary file would
        // corrupt it. Each writes the latest state, so a queued write is never stale.
        await _write.WaitAsync();
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Write-then-replace, like the settings file.
            var temporary = FilePath + ".tmp";
            await using (var stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, Current, FileOptions);
            }

            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Couldn't save where the windows were left ({Path})", FilePath);
        }
        finally
        {
            _write.Release();
        }
    }
}

/// <summary>
/// The contents of <c>ui-state.json</c>. Bounds are in WPF's device-independent units; the trace sizes in CSS pixels
/// (§8.10). A missing value means "never saved": the default applies.
/// </summary>
public sealed record SavedUiState
{
    /// <summary>The main window's normal (restored) bounds — also the size to come back to when it was maximised.</summary>
    public WindowBounds? MainWindow { get; init; }

    public bool MainWindowMaximized { get; init; }

    /// <summary>Where the trace terminal docks when next opened: <see cref="TraceDock.Bottom"/> or <see cref="TraceDock.Right"/>.</summary>
    public TraceDock? TraceDock { get; init; }

    public int? TraceBottomSize { get; init; }

    public int? TraceRightSize { get; init; }

    public WindowBounds? TraceWindow { get; init; }
}
