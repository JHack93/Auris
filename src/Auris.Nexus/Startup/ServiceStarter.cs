using System.ServiceProcess;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Startup;

/// <summary>
/// Step 2 of the startup sequence (src/Auris.Nexus/CLAUDE.md §3.3): make sure <c>AurisService</c> is running before
/// anyone tries the pipe. This is a recovery path, not the normal flow — the service is Automatic-start — and it
/// runs unelevated, which works only because Auris Setup grants the interactive user <c>SERVICE_START</c> on the
/// service's own security descriptor (§3.4, a dependency on a component that does not exist yet). Every failure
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
}

public enum ServiceStartOutcome
{
    AlreadyRunning,
    Started,
    TimedOut,

    /// <summary>Not installed, or the start was refused — surfaced as an explicit error state, never a hang (§3.3).</summary>
    Failed,
}
