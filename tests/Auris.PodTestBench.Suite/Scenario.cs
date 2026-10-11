using System.Text.Json.Nodes;

namespace Auris.PodTestBench.Suite;

/// <summary>What a scenario needs to be attached to.</summary>
public enum ScenarioTarget
{
    /// <summary>A real Pod or a Virtual Pod: everything it asserts is on the wire, or skipped where only a probe could see it.</summary>
    Any,

    /// <summary>A real Pod over WinUSB: it reboots the Pod, enters its loader or writes its flash.</summary>
    RealPod,
}

/// <summary>A named script of steps against the attached Pod.</summary>
/// <param name="Name">The name <c>suite run</c> takes.</param>
/// <param name="Purpose">One line: what it proves, with the chapter that states the rule.</param>
/// <param name="Body">The steps, written against <see cref="ScenarioContext"/>; the first failing step ends it.</param>
public sealed record Scenario(string Name, string Purpose, ScenarioTarget Target, Func<ScenarioContext, Task> Body)
{
    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["target"] = Target.ToString(),
        ["purpose"] = Purpose,
    };
}

/// <summary>A step that did not hold; the message says what was there instead.</summary>
public sealed class ScenarioFailedException(string message) : BenchException(message);

/// <summary>A scenario that cannot run here (a real-Pod scenario on a Virtual Pod, a missing argument): neither passed nor failed.</summary>
public sealed class ScenarioSkippedException(string message) : BenchException(message);

/// <summary>One recorded step: what it did, when, which frames it covers, and how it ended.</summary>
public sealed record StepRecord(int Index, string Kind, string Text, double StartMs, double EndMs, long FromSeq, long ToSeq, string Outcome, string? Detail)
{
    public JsonObject ToJson() => new()
    {
        ["index"] = Index,
        ["kind"] = Kind,
        ["text"] = Text,
        ["startMs"] = StartMs,
        ["durationMs"] = Math.Round(EndMs - StartMs, 1),
        ["frames"] = FromSeq == ToSeq ? null : $"{FromSeq + 1}-{ToSeq}",
        ["outcome"] = Outcome,
        ["detail"] = Detail,
    };
}

/// <summary>How one scenario ended, with every step and the invariant checker's findings during it.</summary>
public sealed record ScenarioReport(
    string Name,
    string Status,
    string? Error,
    double DurationMs,
    long FromSeq,
    long ToSeq,
    IReadOnlyList<StepRecord> Steps,
    IReadOnlyList<Checks.Violation> Violations)
{
    public const string Passed = "passed";
    public const string Failed = "failed";
    public const string Skipped = "skipped";

    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["status"] = Status,
        ["error"] = Error,
        ["durationMs"] = Math.Round(DurationMs, 1),
        ["frames"] = FromSeq == ToSeq ? null : $"{FromSeq + 1}-{ToSeq}",
        ["violations"] = new JsonArray(Violations.Select(v => (JsonNode?)v.ToJson()).ToArray()),
        ["steps"] = new JsonArray(Steps.Select(s => (JsonNode?)s.ToJson()).ToArray()),
    };
}
