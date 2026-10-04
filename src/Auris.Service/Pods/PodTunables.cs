using System.Globalization;

namespace Auris.Service.Pods;

/// <summary>
/// The overrides Service holds for one Pod's timing values (docs/service/19-per-pod-overrides.md §19, docs/service/18-release-variants.md §18.2). Every field is
/// nullable and normally null: the Pod's own compiled-in defaults are its configuration, and an override is the
/// exception a developer deliberately saved for one unit. Persisted on the PC, keyed by serial, never on the Pod —
/// so a Pod carried to another machine arrives with none of this and falls straight back to its own defaults.
/// </summary>
public sealed record PodTunables
{
    public ushort? ResyncTimeoutMs { get; init; }

    public ushort? ServiceStallTimeoutMs { get; init; }

    public ushort? ResyncGraceMs { get; init; }

    public bool IsEmpty => ResyncTimeoutMs is null && ServiceStallTimeoutMs is null && ResyncGraceMs is null;
}

/// <summary>One overridable Pod value: how to read and write it, and what the firmware does without one.</summary>
public sealed record PodTunableDefinition(
    string Key,
    string Description,
    ushort PodDefault,
    Func<PodTunables, ushort?> Read,
    Func<PodTunables, ushort?, PodTunables> Write);

/// <summary>
/// The catalog of Pod values a Dev-Release may override (docs/service/19-per-pod-overrides.md §19.1). Deliberately separate from the Settings Manager's
/// own catalog (docs/service/03-macro-architecture.md §3.8.1), because these are not Service's behaviour: they are one Pod's, held here only because the
/// Pod has nowhere to keep them.
/// </summary>
public static class PodTunableCatalog
{
    /// <summary>
    /// The clamp bounds the firmware itself applies (<c>tunables.c</c>). Service rejects rather than clamps: a
    /// developer who typed an impossible number should be told, not quietly given a different one (docs/service/18-release-variants.md §18.2).
    /// </summary>
    public const ushort MinMs = 200;

    public const ushort MaxMs = 10_000;

    /// <summary>
    /// Keys, and the firmware defaults as of <c>src/Auris.Pod/src/tunables.c</c>. Those defaults are reported so a
    /// developer can see what an override departs from, and are used for nothing else — no value here is compared
    /// against, derived from, or validated against any Service setting (docs/service/18-release-variants.md §18.2). A firmware change that moves one of
    /// them makes the figure shown here stale, and nothing but the display is affected.
    /// </summary>
    public static IReadOnlyList<PodTunableDefinition> All { get; } =
    [
        new(
            "resync-timeout-ms",
            "How long the Pod waits for Service's resync when its own ChangeEnd never reached the host.",
            2000,
            t => t.ResyncTimeoutMs,
            (t, v) => t with { ResyncTimeoutMs = v }),
        new(
            "service-stall-timeout-ms",
            "How long a frame may sit in flight before the Pod concludes nobody is reading it.",
            1000,
            t => t.ServiceStallTimeoutMs,
            (t, v) => t with { ServiceStallTimeoutMs = v }),
        new(
            "resync-grace-ms",
            "How long the Pod waits for something it has reason to expect immediately, after the prompting frame was delivered.",
            400,
            t => t.ResyncGraceMs,
            (t, v) => t with { ResyncGraceMs = v }),
    ];

    public static bool TryGet(string key, out PodTunableDefinition definition)
    {
        definition = All.FirstOrDefault(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase))!;
        return definition is not null;
    }

    public static bool TryParseValue(string text, out ushort value)
    {
        value = 0;
        return ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            && parsed >= MinMs
            && parsed <= MaxMs
            && (value = parsed) == parsed;
    }
}
