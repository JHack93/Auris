using System.Text.Json.Nodes;

namespace Auris.PodTestBench.Shaping;

public enum ShapeAction
{
    /// <summary>The frame never goes out.</summary>
    Drop,

    /// <summary>The frame goes out after <see cref="ShapeRule.DelayMs"/>.</summary>
    Delay,

    /// <summary>The frame goes out twice.</summary>
    Duplicate,

    /// <summary>The frame is held and goes out right after the next frame: the two are swapped.</summary>
    Hold,
}

/// <summary>One standing instruction for outbound frames: which frames (a message name, or <c>*</c>), what to do to
/// them, and for how many more (null: until removed).</summary>
public sealed record ShapeRule(int Id, string Match, ShapeAction Action, int? Remaining, int DelayMs)
{
    public bool Matches(string name) => Match == "*" || Match.Equals(name, StringComparison.OrdinalIgnoreCase);

    public JsonObject ToJson() => new()
    {
        ["id"] = Id,
        ["match"] = Match,
        ["action"] = Action.ToString().ToLowerInvariant(),
        ["remaining"] = Remaining,
        ["delayMs"] = Action == ShapeAction.Delay ? DelayMs : null,
    };
}

/// <summary>One write the shaper decided on.</summary>
public sealed record Emission(byte[] Bytes, string Name, int DelayMs, string? Note);

/// <summary>
/// Drops, delays, duplicates or reorders what the bench sends, for scenarios a correct host never produces. Applies to
/// typed sends only; a raw send is exactly the bytes asked for. Threadless: it decides, the bench carries it out.
/// The first matching rule wins.
/// </summary>
public sealed class OutboundShaper
{
    private readonly List<ShapeRule> _rules = [];
    private (byte[] Bytes, string Name)? _held;
    private int _nextId;

    public IReadOnlyList<ShapeRule> Rules => _rules;

    public bool Holding => _held is not null;

    public ShapeRule Add(string match, ShapeAction action, int? count, int delayMs = 0)
    {
        if (count is <= 0)
        {
            throw new BenchException("a shape rule's count must be positive (leave it out for a standing rule)");
        }

        var rule = new ShapeRule(++_nextId, match, action, count, delayMs);
        _rules.Add(rule);
        return rule;
    }

    public bool Remove(int id) => _rules.RemoveAll(r => r.Id == id) > 0;

    /// <summary>Removes every rule and returns a held frame, if any, so the caller can still send or discard it.</summary>
    public (byte[] Bytes, string Name)? Clear()
    {
        _rules.Clear();
        var held = _held;
        _held = null;
        return held;
    }

    public IReadOnlyList<Emission> Apply(byte[] bytes, string name)
    {
        var emissions = new List<Emission>();
        var index = _rules.FindIndex(r => r.Matches(name));
        var rule = index < 0 ? null : _rules[index];
        if (rule is not null)
        {
            _rules[index] = rule with { Remaining = rule.Remaining - 1 };
            if (_rules[index].Remaining == 0)
            {
                _rules.RemoveAt(index);
            }
        }

        switch (rule?.Action)
        {
            case ShapeAction.Drop:
                break;

            case ShapeAction.Delay:
                emissions.Add(new Emission(bytes, name, rule.DelayMs, $"delayed {rule.DelayMs} ms by rule {rule.Id}"));
                break;

            case ShapeAction.Duplicate:
                emissions.Add(new Emission(bytes, name, 0, null));
                emissions.Add(new Emission(bytes, name, 0, $"duplicate by rule {rule.Id}"));
                break;

            case ShapeAction.Hold when _held is null:
                _held = (bytes, name);
                return emissions;

            case ShapeAction.Hold:
                break; // swapped with the frame already held, below

            default:
                emissions.Add(new Emission(bytes, name, 0, null));
                break;
        }

        if (_held is { } held && rule?.Action != ShapeAction.Hold)
        {
            _held = null;
            emissions.Add(new Emission(held.Bytes, held.Name, 0, "released after the frame that overtook it"));
        }
        else if (_held is { } stillHeld && rule?.Action == ShapeAction.Hold)
        {
            // A second hold while one is held: the first goes out behind this one, which takes its place.
            _held = (bytes, name);
            emissions.Add(new Emission(stillHeld.Bytes, stillHeld.Name, 0, "released by the next hold"));
        }

        return emissions;
    }

    public JsonObject ToJson() => new()
    {
        ["rules"] = new JsonArray(_rules.Select(r => (JsonNode?)r.ToJson()).ToArray()),
        ["holding"] = _held?.Name,
    };
}
