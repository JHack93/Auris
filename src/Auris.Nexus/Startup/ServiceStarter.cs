using System.ServiceProcess;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Startup;

/// <summary>
/// Step 2 of the startup sequence (docs/nexus/03-lifecycle.md §3.3): make sure <c>AurisService</c> is running before
/// anyone tries the pipe. This is a recovery path, not the normal flow — the service is Automatic-start — and it
/// runs unelevated, which works only because Auris Setup grants the interactive user <c>SERVICE_START</c> on the
/// service's own security descriptor (docs/nexus/03-lifecycle.md §3.4, a dependency on a component that does not exist yet). Every failure
/// here is reported, never swallowed and never waited on indefinitely.
/// </summary>
public sealed class ServiceStarter(ILogger<ServiceStarter> logger)
{
    public const string ServiceName = "AurisService";

    public ServiceStartOutcome EnsureRunning(TimeSpan timeout)
    {
        try
        {
            using var controller = new ServiceController(ServiceName);
            var status = controller.Status;
            if (status == ServiceControllerStatus.Running)
            {
                return ServiceStartOutcome.AlreadyRunning;
            }

            logger.LogInformation("Auris Service is {Status}; starting it", status);
            if (status is not (ServiceControllerStatus.StartPending or ServiceControllerStatus.ContinuePending))
            {
                controller.Start();
            }

            controller.WaitForStatus(ServiceControllerStatus.Running, timeout);
            return ServiceStartOutcome.Started;
        }
        catch (InvalidOperationException ex) when (ex.InnerException is not null)
        {
            // Covers both "no such service" (not installed) and an access-denied Start() — the rights Setup grants
            // are missing, e.g. an install that predates it.
            logger.LogError(ex, "Could not start Auris Service");
            return ServiceStartOutcome.Failed;
        }
        catch (System.ServiceProcess.TimeoutException ex)
        {
            logger.LogError(ex, "Auris Service did not reach Running within {Timeout}", timeout);
            return ServiceStartOutcome.TimedOut;
        }
    }

    /// <summary>
    /// Stops and starts the service so its restart-required settings take effect (docs/nexus/10-settings-logs.md §10). Unelevated for the same reason
    /// <see cref="EnsureRunning"/> is — Setup grants <c>SERVICE_STOP</c> as well as <c>SERVICE_START</c> (docs/nexus/03-lifecycle.md §3.4). Blocks
    /// for up to twice <paramref name="timeout"/>; run it off the UI thread. The pipe drops and Nexus reconnects on its own.
    /// </summary>
    public ServiceStartOutcome Restart(TimeSpan timeout)
    {
        try
        {
            using var controller = new ServiceController(ServiceName);
            if (controller.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending))
            {
                logger.LogInformation("Restarting Auris Service to apply settings");
                controller.Stop();
            }

            controller.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
            controller.Start();
            controller.WaitForStatus(ServiceControllerStatus.Running, timeout);
            return ServiceStartOutcome.Started;
        }
        catch (InvalidOperationException ex) when (ex.InnerException is not null)
        {
            logger.LogError(ex, "Could not restart Auris Service");
            return ServiceStartOutcome.Failed;
        }
        catch (System.ServiceProcess.TimeoutException ex)
        {
            logger.LogError(ex, "Auris Service did not restart within {Timeout}", timeout);
            return ServiceStartOutcome.TimedOut;
        }
    }
}

public enum ServiceStartOutcome
{
    AlreadyRunning,
    Started,
    TimedOut,

    /// <summary>Not installed, or the start was refused — surfaced as an explicit error state, never a hang (docs/nexus/03-lifecycle.md §3.3).</summary>
    Failed,
}
