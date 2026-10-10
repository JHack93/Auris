using System.Globalization;
using System.Text.Json.Nodes;
using Auris.PodTestBench.Protocol;

namespace Auris.PodTestBench.Observation;

public enum CompareOp
{
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
}

/// <summary>
/// <c>path op value</c> over a JSON document: <c>session.phase=Active</c>, <c>session.bracket.count&gt;=3</c>. Numbers
/// compare as numbers; anything else as case-insensitive text, a missing or null value reading as <c>null</c>.
/// </summary>
public sealed record Condition(string Path, CompareOp Op, string Value)
{
    private static readonly (string Text, CompareOp Op)[] Operators =
    [
        ("!=", CompareOp.NotEqual), (">=", CompareOp.GreaterOrEqual), ("<=", CompareOp.LessOrEqual),
        ("=", CompareOp.Equal), (">", CompareOp.Greater), ("<", CompareOp.Less),
    ];

    public static Condition Parse(string text)
    {
        foreach (var (symbol, op) in Operators)
        {
            var at = text.IndexOf(symbol, StringComparison.Ordinal);
            if (at > 0)
            {
                return new Condition(text[..at].Trim(), op, text[(at + symbol.Length)..].Trim());
            }
        }

        throw new BenchException($"'{text}' is not a condition; write path=value, or use != < <= > >=");
    }

    public bool Holds(JsonNode? actual)
    {
        var text = Text(actual);
        if (TryNumber(text, out var a) && TryNumber(Value, out var b))
        {
            return Op switch
            {
                CompareOp.Equal => a == b,
                CompareOp.NotEqual => a != b,
                CompareOp.Less => a < b,
                CompareOp.LessOrEqual => a <= b,
                CompareOp.Greater => a > b,
                CompareOp.GreaterOrEqual => a >= b,
                _ => false,
            };
        }

        var equal = string.Equals(text, Value, StringComparison.OrdinalIgnoreCase);
        return Op switch
        {
            CompareOp.Equal => equal,
            CompareOp.NotEqual => !equal,
            _ => false, // an ordering on text holds for nothing
        };
    }

    public static string Text(JsonNode? node) => node switch
    {
        null => "null",
        JsonValue value when value.TryGetValue<string>(out var s) => s,
        JsonValue value when value.TryGetValue<bool>(out var flag) => flag ? "true" : "false",
        _ => node.ToJsonString(),
    };

    public override string ToString() => $"{Path}{Operators.First(o => o.Op == Op).Text}{Value}";

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}

/// <summary>Resolves dotted paths in a state document.</summary>
public static class StatePath
{
    public static JsonNode? Resolve(JsonNode? root, string path) => TryResolve(root, path, out var node) ? node : null;

    /// <summary>Whether <paramref name="path"/> exists; its value may still be JSON null.</summary>
    public static bool TryResolve(JsonNode? root, string path, out JsonNode? node)
    {
        node = root;
        foreach (var part in path.Split('.'))
        {
            switch (node)
            {
                case JsonObject obj when obj.FirstOrDefault(p => p.Key.Equals(part, StringComparison.OrdinalIgnoreCase)) is { Key: not null } entry:
                    node = entry.Value;
                    break;
                case JsonArray array when int.TryParse(part, out var index) && index >= 0 && index < array.Count:
                    node = array[index];
                    break;
                default:
                    node = null;
                    return false;
            }
        }

        return true;
    }
}

/// <summary>
/// A frame to wait for: <c>[in|out] &lt;Name|*&gt; [field op value]…</c>, e.g. <c>in VolumeChanged Volume&gt;=5000</c>.
/// Direction defaults to <c>in</c>, what the Pod sends.
/// </summary>
public sealed record FrameMatch(FrameDirection? Direction, string Name, IReadOnlyList<Condition> Fields)
{
    public static FrameMatch Parse(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        FrameDirection? direction = FrameDirection.In;
        if (parts.Count > 0 && parts[0].ToLowerInvariant() is "in" or "out" or "any")
        {
            direction = parts[0].ToLowerInvariant() switch { "in" => FrameDirection.In, "out" => FrameDirection.Out, _ => null };
            parts.RemoveAt(0);
        }

        if (parts.Count == 0)
        {
            throw new BenchException("a frame match needs a message name, or * for any frame");
        }

        if (parts[0] != "*")
        {
            MessageCatalog.Get(parts[0]); // fails with the catalog's names
        }

        return new FrameMatch(direction, parts[0], parts.Skip(1).Select(Condition.Parse).ToList());
    }

    public bool Matches(FrameRecord frame) =>
        (Direction is null || frame.Direction == Direction)
        && (Name == "*" || frame.Name.Equals(Name, StringComparison.OrdinalIgnoreCase))
        && Fields.All(c => c.Holds(StatePath.Resolve(frame.Decoded.Fields, c.Path)));

    public override string ToString() =>
        string.Join(' ', new[] { Direction?.ToString().ToLowerInvariant() ?? "any", Name }.Concat(Fields.Select(f => f.ToString())));
}
