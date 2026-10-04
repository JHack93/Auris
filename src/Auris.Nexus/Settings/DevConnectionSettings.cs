#if AURIS_DEV_TOOLS
using System.Globalization;
using Auris.Contracts.Pipe;
using Auris.Nexus.Client;

namespace Auris.Nexus.Settings;

/// <summary>
/// The pipe connection's timing knobs, as Dev-Release-only settings (docs/nexus/07-release-variants.md §7.2's Developer
/// Tools category). They exist because a developer chasing a flaky pipe wants to move them, and for no other
/// reason: a user expects a companion app to reconnect on its own without being configured for it, so a normal
/// Release build has no such setting to get wrong — the whole file compiles out (docs/nexus/07-release-variants.md §7.1, absent not refused).
///
/// The shipped defaults are <see cref="NexusClientOptions"/>'s own; these only override them; the reconnect
/// policy itself is documented there (docs/nexus/04-communication.md §4).
/// </summary>
internal static class DevConnectionSettings
{
    public const string ConnectTimeoutKey = "nexus.dev.connect-timeout-ms";
    public const string CommandTimeoutKey = "nexus.dev.command-timeout-ms";
    public const string ReconnectInitialDelayKey = "nexus.dev.reconnect-initial-delay-ms";
    public const string ReconnectMaxDelayKey = "nexus.dev.reconnect-max-delay-ms";
    public const string ReconnectMaxAttemptsKey = "nexus.dev.reconnect-max-attempts";

    // Backlog D3 (2026-09-24): the rest of the connection's timing constants, and the trace history.
    public const string ReconnectBackoffFactorKey = "nexus.dev.reconnect-backoff-factor";
    public const string InitializingRetryDelayKey = "nexus.dev.initializing-retry-delay-ms";
    public const string InitializingBudgetKey = "nexus.dev.initializing-budget-ms";
    public const string ServiceStartTimeoutKey = "nexus.dev.service-start-timeout-ms";
    public const string StopWaitKey = "nexus.dev.stop-wait-ms";
    public const string TraceHistoryKey = "nexus.dev.trace-history";

    private static readonly NexusClientOptions Shipped = new();

    public static IReadOnlyList<SettingInfo> Defaults { get; } =
    [
        Number(ConnectTimeoutKey, SettingScope.NexusService, Shipped.ConnectTimeout.TotalMilliseconds, 250, 60_000,
            "How long one attempt waits for the pipe before giving up."),
        Number(CommandTimeoutKey, SettingScope.NexusService, Shipped.CommandTimeout.TotalMilliseconds, 250, 120_000,
            "How long a single command waits for its response."),
        Number(ReconnectInitialDelayKey, SettingScope.NexusService, Shipped.ReconnectInitialDelay.TotalMilliseconds, 50, 10_000,
            "Delay before the first reconnect attempt after a drop; doubles from there."),
        Number(ReconnectMaxDelayKey, SettingScope.NexusService, Shipped.ReconnectMaxDelay.TotalMilliseconds, 250, 60_000,
            "Cap on the doubling reconnect delay."),
        Number(ReconnectMaxAttemptsKey, SettingScope.NexusService, Shipped.ReconnectMaxAttempts, 1, 100,
            "Reconnect attempts before Nexus settles on showing a disconnected UI."),
        Number(ReconnectBackoffFactorKey, SettingScope.NexusService, Shipped.ReconnectBackoffFactor, 1, 10,
            "What the reconnect delay is multiplied by after each failed attempt."),
        Number(InitializingRetryDelayKey, SettingScope.NexusService, Shipped.InitializingRetryDelay.TotalMilliseconds, 50, 10_000,
            "Delay between retries while Auris Service is still starting up."),
        Number(InitializingBudgetKey, SettingScope.NexusService, Shipped.InitializingBudget.TotalMilliseconds, 1_000, 300_000,
            "How long to keep retrying while Auris Service is still starting up."),
        Number(ServiceStartTimeoutKey, SettingScope.Nexus, Shipped.ServiceStartTimeout.TotalMilliseconds, 1_000, 300_000,
            "How long to wait for the Windows service to start."),
        Number(StopWaitKey, SettingScope.NexusService, Shipped.StopWait.TotalMilliseconds, 100, 30_000,
            "How long closing a connection waits for its background work to stop."),
        Number(TraceHistoryKey, SettingScope.Nexus, Trace.TraceLog.DefaultCapacity, 100, 100_000,
            "Trace lines the terminal keeps before dropping the oldest."),
    ];

    /// <summary>Applies whatever is stored over the shipped defaults. A missing or unparsable value keeps its default.</summary>
    public static NexusClientOptions Apply(NexusClientOptions options, LocalSettingsStore store) => options with
    {
        ConnectTimeout = Milliseconds(store, ConnectTimeoutKey, options.ConnectTimeout),
        CommandTimeout = Milliseconds(store, CommandTimeoutKey, options.CommandTimeout),
        ReconnectInitialDelay = Milliseconds(store, ReconnectInitialDelayKey, options.ReconnectInitialDelay),
        ReconnectMaxDelay = Milliseconds(store, ReconnectMaxDelayKey, options.ReconnectMaxDelay),
        ReconnectMaxAttempts = Integer(store, ReconnectMaxAttemptsKey, options.ReconnectMaxAttempts),
        ReconnectBackoffFactor = double.TryParse(store.Get(ReconnectBackoffFactorKey), NumberStyles.Float, CultureInfo.InvariantCulture, out var factor)
            ? factor
            : options.ReconnectBackoffFactor,
        InitializingRetryDelay = Milliseconds(store, InitializingRetryDelayKey, options.InitializingRetryDelay),
        InitializingBudget = Milliseconds(store, InitializingBudgetKey, options.InitializingBudget),
        ServiceStartTimeout = Milliseconds(store, ServiceStartTimeoutKey, options.ServiceStartTimeout),
        StopWait = Milliseconds(store, StopWaitKey, options.StopWait),
    };

    /// <summary>The trace terminal's history size; read once, when the trace log is first created.</summary>
    public static int TraceHistory(LocalSettingsStore store) => Integer(store, TraceHistoryKey, Trace.TraceLog.DefaultCapacity);

    private static SettingInfo Number(string key, SettingScope scope, double @default, double min, double max, string description) =>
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
            // Read once at startup (and the trace history when the log is first made), so a change waits for the
            // restart instead of applying half-way through a connection's life.
            RequiresRestart: true,
            IsDeveloperTool: true,
            Scope: scope);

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
