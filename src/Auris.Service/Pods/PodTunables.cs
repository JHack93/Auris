using System.Text.Json;
using System.Text.Json.Serialization;
using Auris.Contracts.Protocol;

namespace Auris.Service.Pods;

/// <summary>
/// The overrides Service holds for one Pod's tunables (docs/service/19-per-pod-overrides.md §19, docs/service/18-release-variants.md §18.2): the
/// values a developer saved that differ from the Pod's own, by contract key. Normally there are none — the Pod's
/// defaults are its configuration — and a Pod with none is sent an empty set, which means "all defaults". Persisted on
/// the PC, keyed by serial, never on the Pod, so a Pod carried to another machine arrives with none of this.
/// The catalog — keys, types, defaults, ranges — is the contract's (<see cref="TunableCatalog"/>), not a copy kept here.
/// </summary>
[JsonConverter(typeof(PodTunablesJsonConverter))]
public sealed record PodTunables
{
    private readonly SortedDictionary<TunableKey, long> _overrides;

    public PodTunables(IEnumerable<KeyValuePair<TunableKey, long>> overrides) => _overrides = new(overrides.ToDictionary());

    public static PodTunables None { get; } = new([]);

    public IReadOnlyDictionary<TunableKey, long> Overrides => _overrides;

    public bool IsEmpty => _overrides.Count == 0;

    public long? Get(TunableKey key) => _overrides.TryGetValue(key, out var value) ? value : null;

    /// <summary>A copy with <paramref name="key"/> set to <paramref name="value"/>, or removed when it is null.</summary>
    public PodTunables With(TunableKey key, long? value)
    {
        var next = new Dictionary<TunableKey, long>(_overrides);
        if (value is { } v)
        {
            next[key] = v;
        }
        else
        {
            next.Remove(key);
        }

        return new PodTunables(next);
    }

    /// <summary>The <c>TunablesSet</c> payload: every override, in key order.</summary>
    public byte[] ToSetPayload() => BulkCodec.WriteTunablesSet(_overrides);

    public bool Equals(PodTunables? other) => other is not null && _overrides.SequenceEqual(other._overrides);

    public override int GetHashCode() => _overrides.Count;
}

/// <summary>Contract-side lookups for a Pod tunable by its pipe name (<c>arc-change-rate</c>).</summary>
public static class PodTunableNames
{
    public static bool TryGet(string name, out TunableDefinition definition)
    {
        definition = TunableCatalog.All.FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase))!;
        return definition is not null;
    }

    public static string[] All => [.. TunableCatalog.All.Select(d => d.Name)];
}

/// <summary>
/// <c>state.json</c>'s shape for a Pod's overrides since 2.3: an object of contract name → value, in catalog order. It also
/// reads 2.2's three camel-case timing fields, so overrides saved before the catalog moved to the contract survive; a
/// name this build does not know (a newer Service's) is skipped, as a minor version's additions are.
/// </summary>
internal sealed class PodTunablesJsonConverter : JsonConverter<PodTunables>
{
    private static readonly Dictionary<string, TunableKey> Legacy = new(StringComparer.Ordinal)
    {
        ["resyncTimeoutMs"] = TunableKey.ResyncTimeoutMs,
        ["serviceStallTimeoutMs"] = TunableKey.ServiceStallTimeoutMs,
        ["resyncGraceMs"] = TunableKey.ResyncGraceMs,
    };

    public override PodTunables Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("Pod tunables must be an object.");
        }

        var values = new Dictionary<TunableKey, long>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString()!;
            reader.Read();
            if (reader.TokenType != JsonTokenType.Number)
            {
                reader.Skip();
                continue;
            }

            var value = reader.GetInt64();
            if (PodTunableNames.TryGet(name, out var definition))
            {
                values[definition.Key] = value;
            }
            else if (Legacy.TryGetValue(name, out var key))
            {
                values[key] = value;
            }
        }

        return new PodTunables(values);
    }

    public override void Write(Utf8JsonWriter writer, PodTunables value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var definition in TunableCatalog.All)
        {
            if (value.Get(definition.Key) is { } v)
            {
                writer.WriteNumber(definition.Name, v);
            }
        }

        writer.WriteEndObject();
    }
}
