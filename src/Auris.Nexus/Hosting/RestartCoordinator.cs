using System.Diagnostics;
using System.Windows;
using Auris.Nexus.Client;
using Auris.Nexus.Settings;
using Auris.Nexus.Startup;
using Auris.Nexus.State;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Applies restart-required settings (docs/nexus/10-settings-logs.md §10). Each component runs on the values it loaded at
/// startup until it restarts, so a saved change is <em>pending</em>, reported per setting as
/// <c>SettingInfo.RunningValue</c>; this works out what that means as a whole and restarts only what is needed:
/// Service when one of its settings is pending, Nexus when one of its own is. Restarting Service needs no Nexus restart —
/// the pipe drops and Nexus reconnects on its own.
/// </summary>
public sealed class RestartCoordinator : IDisposable
{
    private readonly NexusState state;
    private readonly LocalSettingsStore local;
    private readonly ServiceStarter starter;
    private readonly NexusClient client;
    private readonly ILogger<RestartCoordinator> logger;

    public RestartCoordinator(
        NexusState state,
        LocalSettingsStore local,
        ServiceStarter starter,
        NexusClient client,
        ILogger<RestartCoordinator> logger)
    {
        this.state = state;
        this.local = local;
        this.starter = starter;
        this.client = client;
        this.logger = logger;

        state.Changed += OnSourceChanged;
        local.SettingChanged += OnLocalSettingChanged;
    }

    /// <summary>
    /// Raised whenever the pending state may have changed — Service's half moves through the state mirror
    /// (setting-changed, reconnects), Nexus's own through the local store.
    /// </summary>
    public event Action? Changed;

    public void Dispose()
    {
        state.Changed -= OnSourceChanged;
        local.SettingChanged -= OnLocalSettingChanged;
    }

    private void OnSourceChanged() => Changed?.Invoke();

    private void OnLocalSettingChanged(Contracts.Pipe.SettingInfo _) => Changed?.Invoke();

    /// <summary>The argument a relaunched Nexus is given: wait for this process id to exit before taking the single-instance lock.</summary>
    public const string RestartedFromArgument = "--restarted-from";

    public bool ServicePending => state.ServiceSettings.Any(s => s.IsRestartPending);

    public bool NexusPending => local.All().Any(s => s.IsRestartPending);

    public bool AnyPending => ServicePending || NexusPending;

    /// <summary>
    /// A Debug build's Service runs under <c>dotnet run</c>, not the Service Control Manager, so Nexus cannot restart it
    /// (docs/nexus/03-lifecycle.md §3.6); a developer restarts it by hand. Installed builds restart it themselves.
    /// </summary>
    public bool CanRestartService => !BuildIdentity.IsDebug;

    /// <summary>Whether "Restart now" would restart anything at all.</summary>
    public bool CanRestartAutomatically => NexusPending || (ServicePending && CanRestartService);

    /// <summary>A Service setting is pending and this build cannot restart Service itself.</summary>
    public bool ServiceNeedsManualRestart => ServicePending && !CanRestartService;

    /// <summary>The <c>UiText</c> key that says what a restart would do, for the banner and the prompt alike.</summary>
    public string DescriptionKey => (ServicePending, NexusPending, CanRestartService) switch
    {
        (true, true, true) => "Restart_Both",
        (true, true, false) => "Restart_NexusAndServiceByHand",
        (true, false, true) => "Restart_Service",
        (true, false, false) => "Restart_ServiceByHand",
        _ => "Restart_Nexus",
    };

    /// <summary>
    /// Restarts what is pending. Returns an error to show, or null. When Nexus itself is pending this relaunches it and
    /// shuts this process down, so on success nothing after the call runs in this instance.
    /// </summary>
    public async Task<string?> RestartNowAsync()
    {
        var restartNexus = NexusPending;
        if (ServicePending && CanRestartService)
        {
            var outcome = await Task.Run(() => starter.Restart(client.Options.ServiceStartTimeout));
            if (outcome is ServiceStartOutcome.Failed or ServiceStartOutcome.TimedOut)
            {
                return outcome == ServiceStartOutcome.TimedOut
                    ? "Auris Service did not restart in time."
                    : "Couldn't restart Auris Service. This account may lack permission to stop and start it.";
            }
        }

        if (restartNexus)
        {
            RelaunchNexus();
        }

        return null;
    }

    /// <summary>
    /// Starts a new Nexus with the same arguments and closes this one. The new process waits for this one to exit
    /// before taking the single-instance lock (<see cref="WaitForPreviousInstance"/>) — otherwise it would find the lock
    /// still held, bring this dying instance forward, and exit. Also used after a packages update, whose packs Nexus
    /// reads at startup.
    /// </summary>
    public void RelaunchNexus(string reason = "to apply settings")
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("The Nexus executable path is unknown.");
        var arguments = WithoutRestartedFrom(Environment.GetCommandLineArgs().Skip(1).ToList());
        arguments.Add(RestartedFromArgument);
        arguments.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        logger.LogInformation("Restarting Auris Nexus {Reason}", reason);
        Process.Start(start);
        Application.Current.Dispatcher.Invoke(() => Application.Current.Shutdown());
    }

    /// <summary>
    /// Called first thing by a relaunched Nexus. Blocks — this runs on the synchronous startup path before any window
    /// or async work exists — for at most <paramref name="timeout"/>; a previous instance that does not exit by then is
    /// left to the single-instance guard.
    /// </summary>
    public static void WaitForPreviousInstance(string[] args, TimeSpan timeout)
    {
        var index = Array.FindIndex(args, a => a.Equals(RestartedFromArgument, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index + 1 >= args.Length || !int.TryParse(args[index + 1], out var pid))
        {
            return;
        }

        try
        {
            using var previous = Process.GetProcessById(pid);
            previous.WaitForExit(timeout);
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
    }

    private static List<string> WithoutRestartedFrom(List<string> arguments)
    {
        var index = arguments.FindIndex(a => a.Equals(RestartedFromArgument, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            arguments.RemoveRange(index, Math.Min(2, arguments.Count - index));
        }

        return arguments;
    }
}
