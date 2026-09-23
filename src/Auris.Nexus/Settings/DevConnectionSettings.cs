#if AURIS_DEV_TOOLS
using System.Globalization;
using Auris.Contracts.Pipe;
using Auris.Nexus.Client;

namespace Auris.Nexus.Settings;

/// <summary>
/// The pipe connection's timing knobs, as Dev-Release-only settings (src/Auris.Nexus/CLAUDE.md §7.2's Developer
/// Tools category). They exist because a developer chasing a flaky pipe wants to move them, and for no other
/// reason: a user expects a companion app to reconnect on its own without being configured for it, so a normal
/// Release build has no such setting to get wrong — the whole file compiles out (§7.1, absent not refused).
///
/// The shipped defaults are <see cref="NexusClientOptions"/>'s own; these only override them, and §13's reconnect
/// policy item stays answered there rather than here.
/// </summary>
internal static class DevConnectionSettings
{
    public const string ConnectTimeoutKey = "nexus.dev.connect-timeout-ms";
    public const string CommandTimeoutKey = "nexus.dev.command-timeout-ms";
    public const string ReconnectInitialDelayKey = "nexus.dev.reconnect-initial-delay-ms";
    public const string ReconnectMaxDelayKey = "nexus.dev.reconnect-max-delay-ms";
    public const string ReconnectMaxAttemptsKey = "nexus.dev.reconnect-max-attempts";

    private static readonly NexusClientOptions Shipped = new();

    public static IReadOnlyList<SettingInfo> Defaults { get; } =
    [
        Number(ConnectTimeoutKey, Shipped.ConnectTimeout.TotalMilliseconds, 250, 60_000,
            "How long one attempt waits for the pipe before giving up."),
        Number(CommandTimeoutKey, Shipped.CommandTimeout.TotalMilliseconds, 250, 120_000,
            "How long a single command waits for its response."),
        Number(ReconnectInitialDelayKey, Shipped.ReconnectInitialDelay.TotalMilliseconds, 50, 10_000,
            "Delay before the first reconnect attempt after a drop; doubles from there."),
        Number(ReconnectMaxDelayKey, Shipped.ReconnectMaxDelay.TotalMilliseconds, 250, 60_000,
            "Cap on the doubling reconnect delay."),
        Number(ReconnectMaxAttemptsKey, Shipped.ReconnectMaxAttempts, 1, 100,
            "Reconnect attempts before Nexus settles on showing a disconnected UI."),
    ];

    /// <summary>Applies whatever is stored over the shipped defaults. A missing or unparsable value keeps its default.</summary>
    public static NexusClientOptions Apply(NexusClientOptions options, LocalSettingsStore store) => options with
    {
        ConnectTimeout = Milliseconds(store, ConnectTimeoutKey, options.ConnectTimeout),
        CommandTimeout = Milliseconds(store, CommandTimeoutKey, options.CommandTimeout),
        ReconnectInitialDelay = Milliseconds(store, ReconnectInitialDelayKey, options.ReconnectInitialDelay),
        ReconnectMaxDelay = Milliseconds(store, ReconnectMaxDelayKey, options.ReconnectMaxDelay),
        ReconnectMaxAttempts = Integer(store, ReconnectMaxAttemptsKey, options.ReconnectMaxAttempts),
    };

    private static SettingInfo Number(string key, double @default, double min, double max, string description) =>
        new(
            key,
            Value: @default.ToString(CultureInfo.InvariantCulture),
            Default: @default.ToString(CultureInfo.InvariantCulture),
            description,
            SettingCategory.Developer,
            SettingOwner.Nexus,
            Type: "number",
            AllowedValues: null,
            min,
            max,
            // Read when a connection is opened, so a change lands on the next connect rather than the current one.
            RequiresRestart: true,
            IsDeveloperTool: true);

    private static TimeSpan Milliseconds(LocalSettingsStore store, string key, TimeSpan fallback) =>
        double.TryParse(store.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? TimeSpan.FromMilliseconds(value)
            : fallback;

    private static int Integer(LocalSettingsStore store, string key, int fallback) =>
        int.TryParse(store.Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
}
#endif
