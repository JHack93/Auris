using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Auris.Service.Settings;

namespace Auris.Service.Hosting;

/// <summary>
/// Renews the Windows Service Control Manager's stop-pending wait hint at each shutdown phase boundary (§8), so a
/// slow-but-bounded shutdown is never mistaken for a hang. Unlike <see cref="HostOptions.ShutdownTimeout"/> — a
/// single flat .NET-only cap on how long the host waits before giving up internally — the SCM's own checkpoint
/// protocol is a rolling window: each report resets the SCM's countdown to the given hint from that moment, so the
/// right strategy is "extend by the next phase's expected duration" at each boundary, not one precomputed total.
/// A no-op outside a real Windows Service (dev console, tests) via <see cref="NullShutdownCheckpoint"/>.
/// </summary>
public interface IShutdownCheckpoint
{
    /// <summary>Call at the start of a bounded shutdown phase, with that phase's own expected worst-case duration.</summary>
    void Report(TimeSpan nextPhaseHint);
}

public sealed class NullShutdownCheckpoint : IShutdownCheckpoint
{
    public void Report(TimeSpan nextPhaseHint)
    {
    }
}

/// <summary>
/// Subclasses the framework's own <see cref="WindowsServiceLifetime"/> (unsealed for exactly this purpose) purely
/// to reach <see cref="ServiceBase.RequestAdditionalTime(TimeSpan)"/> — its own <c>OnStop</c> already blocks for up
/// to <see cref="HostOptions.ShutdownTimeout"/> waiting for the host to finish (it never renews the SCM checkpoint
/// itself), and nothing about that blocking wait is overridden here.
/// </summary>
public sealed class AurisServiceLifetime(
    IHostEnvironment environment,
    IHostApplicationLifetime applicationLifetime,
    ILoggerFactory loggerFactory,
    IOptions<HostOptions> optionsAccessor,
    IOptions<WindowsServiceLifetimeOptions> windowsServiceOptionsAccessor)
    : WindowsServiceLifetime(environment, applicationLifetime, loggerFactory, optionsAccessor, windowsServiceOptionsAccessor), IShutdownCheckpoint
{
    public void Report(TimeSpan nextPhaseHint)
    {
        try
        {
            RequestAdditionalTime(nextPhaseHint);
        }
        catch (InvalidOperationException)
        {
            // Not currently in a pending state (stop already completed, or called outside a real SCM-driven
            // stop) — nothing to renew; never a reason to fail shutdown.
        }
    }
}

/// <summary>
/// Expected worst-case duration of each bounded shutdown phase (§8), used as the SCM wait-hint reported at that
/// phase's start (<see cref="IShutdownCheckpoint"/>). <strong>Guessed from the code's own internal bounds, not
/// measured</strong> — no real Pod or installed service exists yet to validate against (root §9, §15.6). Revisit
/// once Auris Pod hardware and Auris Setup both exist: watch actual shutdown timing (Event Viewer's System log
/// flags a service that overruns its wait hint) with a real Pod attached and, ideally, more than one. Since
/// 2026-09-24 each is a developer setting (<see cref="ServiceSettings"/>), read at stop time, so a measured value can be
/// tried without a rebuild; the defaults are the original guesses.
/// </summary>
public static class ShutdownPhaseHints
{
    /// <summary>Pairs disposed, `ServiceStopping` sent, every Pod detached (parallel across Pods). Bounded by the Pod
    /// detach drain (1s) plus the WinUSB transport's own close-drain (two sequential 2s waits) — worst case ~5s per
    /// Pod, parallelized; padded for more than the single Pod in current real-world use.</summary>
    public static TimeSpan PodDetach(ServiceSettings settings) => TimeSpan.FromMilliseconds(settings.ShutdownPodDetachMs);

    /// <summary>Final `state.json` write. Normally sub-second; padded for a slow disk or antivirus scan.</summary>
    public static TimeSpan PersistenceFlush(ServiceSettings settings) => TimeSpan.FromMilliseconds(settings.ShutdownPersistenceFlushMs);

    /// <summary>A discovery watcher's sources stopping (CM/COM notification unregistration, device handle close) —
    /// sequential across a watcher's sources, no per-source timeout of their own today.</summary>
    public static TimeSpan DiscoveryWatcherStop(ServiceSettings settings) => TimeSpan.FromMilliseconds(settings.ShutdownWatcherStopMs);

    /// <summary>Pipe sessions closing, parallel across sessions, each bounded by the session close timeout.</summary>
    public static TimeSpan PipeSessionsClose(ServiceSettings settings) => TimeSpan.FromMilliseconds(settings.ShutdownPipeSessionsMs);
}
