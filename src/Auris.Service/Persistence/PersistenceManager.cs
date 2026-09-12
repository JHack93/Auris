using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Service.Common;
using Auris.Service.Hosting;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Persistence;

/// <summary>
/// Contents of <c>state.json</c>: associations, custom names — never live volume/mute (src/Auris.Service/CLAUDE.md §3.7).
/// Schema is provisional (open item §14).
/// </summary>
public sealed record PersistedState(int SchemaVersion, IReadOnlyList<PersistedPod> Pods, IReadOnlyList<PersistedAudio> Audios)
{
    public const int CurrentSchemaVersion = 1;

    public static PersistedState Empty { get; } = new(CurrentSchemaVersion, [], []);
}

public sealed record PersistedPod(string Serial, string? Name, string? PairedEndpointId);

public sealed record PersistedAudio(string EndpointId, string FriendlyName, AudioFlow Flow, string? Name);

/// <summary>Called only from the Orchestrator's serialized loop, so implementations need no concurrency control.</summary>
public interface IPersistenceManager
{
    Task<PersistedState> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(PersistedState state, CancellationToken cancellationToken);
}

public sealed class JsonFilePersistenceManager(AurisPaths paths, TimeProvider timeProvider, ILogger<JsonFilePersistenceManager> logger)
    : IPersistenceManager
{
    private static readonly JsonSerializerOptions FileJsonOptions = new(PipeProtocol.JsonOptions) { WriteIndented = true };

    public async Task<PersistedState> LoadAsync(CancellationToken cancellationToken)
    {
        var path = paths.StateFile;
        if (!File.Exists(path))
        {
            logger.LogInformation("No persisted state at {Path}; starting empty", path);
            return PersistedState.Empty;
        }

        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            var state = await JsonSerializer.DeserializeAsync<PersistedState>(stream, FileJsonOptions, cancellationToken)
                ?? throw new JsonException("state.json is empty.");

            if (state.SchemaVersion != PersistedState.CurrentSchemaVersion)
            {
                // Migration mechanism is an open item (§14); fail loudly rather than guess.
                throw new NotSupportedException(
                    $"state.json schema version {state.SchemaVersion} is not supported (expected {PersistedState.CurrentSchemaVersion}).");
            }

            logger.LogInformation("Loaded persisted state: {PodCount} pods, {AudioCount} audio endpoints", state.Pods.Count, state.Audios.Count);
            return state;
        }
        catch (JsonException ex)
        {
            var quarantined = AtomicFile.Quarantine(path, timeProvider);
            logger.LogError(ex, "state.json is unreadable; moved to {QuarantinePath} and starting empty", quarantined);
            return PersistedState.Empty;
        }
    }

    public async Task SaveAsync(PersistedState state, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(state, FileJsonOptions);
        await AtomicFile.WriteAllTextAsync(paths.StateFile, json, cancellationToken);
        logger.LogDebug("Persisted state saved ({PodCount} pods, {AudioCount} audio endpoints)", state.Pods.Count, state.Audios.Count);
    }
}
