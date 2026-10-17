using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Auris.Contracts.Pipe;
using Auris.Service.Common;
using Auris.Service.Diagnostics;
using Auris.Service.Hosting;
using Auris.Service.Pods;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Persistence;

/// <summary>
/// <c>state.json</c> schema version (docs/service/03-macro-architecture.md §3.7): a minor bump is additive and read leniently, a
/// major bump is breaking and migrated by the installer, never by Service's own startup.
/// </summary>
[JsonConverter(typeof(SchemaVersionJsonConverter))]
public readonly record struct SchemaVersion(int Major, int Minor)
{
    public override string ToString() => $"{Major}.{Minor}";

    public static bool TryParse(string? text, out SchemaVersion version)
    {
        version = default;
        var parts = text?.Split('.');
        if (parts is not { Length: 2 }
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
        {
            return false;
        }

        version = new SchemaVersion(major, minor);
        return true;
    }
}

/// <summary>Writes <c>"Major.Minor"</c>; also reads the flat integer of schema 1, which predates the split, as <c>1.0</c>.</summary>
internal sealed class SchemaVersionJsonConverter : JsonConverter<SchemaVersion>
{
    public override SchemaVersion Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Number when reader.TryGetInt32(out var flat) => new SchemaVersion(flat, 0),
            JsonTokenType.String when SchemaVersion.TryParse(reader.GetString(), out var version) => version,
            _ => throw new JsonException("schemaVersion must be \"Major.Minor\"."),
        };

    public override void Write(Utf8JsonWriter writer, SchemaVersion value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

/// <summary>
/// Contents of <c>state.json</c>: associations, custom names and audio identity snapshots — never live volume/mute
/// (docs/service/03-macro-architecture.md §3.7, docs/service/17-audio-endpoint-identity.md §17.1).
/// </summary>
public sealed record PersistedState(SchemaVersion SchemaVersion, IReadOnlyList<PersistedPod> Pods, IReadOnlyList<PersistedAudio> Audios)
{
    /// <summary>
    /// 2.0: audio entities keyed by a Service-generated ID with an identity snapshot (docs/service/17-audio-endpoint-identity.md §17), instead of 1's raw endpoint ID.
    /// 2.1 (additive): endpoint and adapter names, slot and form factor in the snapshot.
    /// 2.2 (additive): per-Pod timing overrides (docs/service/19-per-pod-overrides.md §19); absent for every Pod that has none, which is the normal case.
    /// 2.3 (additive): the overrides by contract name, for every tunable in the catalog; 2.2's three fields are still read.
    /// 3.0: 2.3's shape unchanged, the 1.0 cut-off from the 0.x betas; Auris Setup's migrate-state.ps1 rewrites the version.
    /// </summary>
    public static readonly SchemaVersion CurrentSchemaVersion = new(3, 0);

    public static PersistedState Empty { get; } = new(CurrentSchemaVersion, [], []);
}

/// <summary>
/// One Pod. <c>Tunables</c> is the optional per-Pod override set of docs/service/19-per-pod-overrides.md §19 — null for every Pod nobody has tuned, and
/// on the PC rather than the device on purpose (docs/service/18-release-variants.md §18.2), so moving a Pod to another machine leaves its tuning behind.
/// </summary>
public sealed record PersistedPod(string Serial, string? Name, Guid? PairedAudioId, PodTunables? Tunables = null);

/// <summary>
/// One audio entity (docs/service/17-audio-endpoint-identity.md §17.1): its Service-generated ID and the identity metadata it was last seen with. The raw Core
/// Audio endpoint ID is deliberately absent — it is a live, session-scoped fact. <c>Slot</c> is
/// <c>"&lt;filter reference&gt;#&lt;pin&gt;"</c>, e.g. <c>"\waveout2#65536"</c>.
/// </summary>
public sealed record PersistedAudio(
    Guid Id,
    string FriendlyName,
    AudioFlow Flow,
    string? Name,
    string? HardwareInstanceId,
    Guid? ContainerId,
    string? EndpointName = null,
    string? AdapterName = null,
    string? Slot = null,
    uint? FormFactor = null);

/// <summary>Called only from the Orchestrator's serialized loop, so implementations need no concurrency control.</summary>
public interface IPersistenceManager
{
    Task<PersistedState> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(PersistedState state, CancellationToken cancellationToken);
}

public sealed class JsonFilePersistenceManager(
    AurisPaths paths,
    TimeProvider timeProvider,
    ServiceDiagnostics diagnostics,
    ILogger<JsonFilePersistenceManager> logger)
    : IPersistenceManager
{
    private static readonly JsonSerializerOptions FileJsonOptions = new(PipeProtocol.JsonOptions) { WriteIndented = true };

    public async Task<PersistedState> LoadAsync(CancellationToken cancellationToken)
    {
        var path = paths.StateFile;
        if (!File.Exists(path))
        {
            logger.LogInformation("No persisted state at {Path}; starting empty", path);
            diagnostics.PersistenceLoaded(null, quarantined: false, quarantinePath: null);
            return PersistedState.Empty;
        }

        PersistedState state;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            state = await JsonSerializer.DeserializeAsync<PersistedState>(stream, FileJsonOptions, cancellationToken)
                ?? throw new JsonException("state.json is empty.");
        }
        catch (JsonException ex)
        {
            var quarantined = AtomicFile.Quarantine(path, timeProvider);
            logger.LogError(ex, "state.json is unreadable; moved to {QuarantinePath} and starting empty", quarantined);

            // docs/service/21-pipe-surface-audit.md §21: an empty registry after a quarantine looks exactly like a fresh install from the pipe. It should not.
            diagnostics.PersistenceLoaded(null, quarantined: true, quarantinePath: quarantined);
            return PersistedState.Empty;
        }

        var expected = PersistedState.CurrentSchemaVersion;
        if (state.SchemaVersion.Major != expected.Major)
        {
            // docs/service/03-macro-architecture.md §3.7: a major change is the installer's migration to perform; never guess at it here. The file is left as is.
            throw new NotSupportedException(
                $"state.json has schema version {state.SchemaVersion}, but this Auris Service reads major version {expected.Major}. " +
                "It must be migrated by the installer (or removed, on a development machine) before the service can start.");
        }

        // Minor differences are additive only: unknown fields were ignored, missing ones are defaulted here.
        state = state with
        {
            Pods = state.Pods?.Where(p => p is not null).ToArray() ?? [],
            Audios = state.Audios?.Where(a => a is not null).Select(a => a with { FriendlyName = a.FriendlyName ?? "" }).ToArray() ?? [],
        };

        diagnostics.PersistenceLoaded(state.SchemaVersion, quarantined: false, quarantinePath: null);
        if (state.SchemaVersion != expected)
        {
            logger.LogInformation("state.json has schema version {Found}; read as {Expected}", state.SchemaVersion, expected);
        }

        logger.LogInformation("Loaded persisted state: {PodCount} pods, {AudioCount} audio endpoints", state.Pods.Count, state.Audios.Count);
        return state;
    }

    public async Task SaveAsync(PersistedState state, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(state, FileJsonOptions);
        await AtomicFile.WriteAllTextAsync(paths.StateFile, json, cancellationToken);
        logger.LogDebug("Persisted state saved ({PodCount} pods, {AudioCount} audio endpoints)", state.Pods.Count, state.Audios.Count);
    }
}
