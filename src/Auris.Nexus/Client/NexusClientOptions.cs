using Auris.Contracts.Pipe;

namespace Auris.Nexus.Client;

/// <summary>
/// Connection policy for <see cref="NexusClient"/>. The reconnect values (docs/nexus/04-communication.md §4)
/// are a concrete first default rather than left unset: fast enough
/// that a Service restart is invisible, bounded so a Service that is genuinely gone surfaces as disconnected UI
/// instead of an endless spinner.
/// </summary>
public sealed record NexusClientOptions
{
    public string PipeName { get; init; } = Hosting.BuildIdentity.DefaultPipeName;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Backoff for an unexpected drop: doubles from <see cref="ReconnectInitialDelay"/> up to this cap.</summary>
    public TimeSpan ReconnectInitialDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    public TimeSpan ReconnectMaxDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>What the reconnect delay is multiplied by after each failed attempt, up to <see cref="ReconnectMaxDelay"/>.</summary>
    public double ReconnectBackoffFactor { get; init; } = 2;

    /// <summary>Bound on waiting for the connection supervisor, and for a connection's read loop, to stop on close.</summary>
    public TimeSpan StopWait { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long startup waits for the Windows service to reach Running after starting it (docs/nexus/03-lifecycle.md §3.3 step 2).</summary>
    public TimeSpan ServiceStartTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Attempts in the fast burst, after which the state goes <see cref="NexusConnectionState.Disconnected"/> so the
    /// UI can say so. Not a budget after which Nexus stops trying: retries continue at
    /// <see cref="ReconnectMaxDelay"/> until Service is back, because a companion app should notice that by itself.
    /// </summary>
    public int ReconnectMaxAttempts { get; init; } = 12;

    /// <summary>
    /// Service answers with <see cref="CommandStatus.Initializing"/> while it is still doing its own bootstrap pass
    /// (docs/service/07-startup.md §7). Retrying that is the one sanctioned retry loop in Nexus
    /// (docs/nexus/03-lifecycle.md §3.3 step 3) — bounded here, never sustained.
    /// </summary>
    public TimeSpan InitializingRetryDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    public TimeSpan InitializingBudget { get; init; } = TimeSpan.FromSeconds(30);
}

public enum NexusConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
}
