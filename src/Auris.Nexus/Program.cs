using Auris.Nexus.Client;
using Auris.Nexus.Headless;
using Auris.Nexus.Hosting;
using Auris.Nexus.Startup;
using Auris.Nexus.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Photino.Blazor;

namespace Auris.Nexus;

public static class Program
{
    [STAThread]
    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        // The back end is finished and testable before any screen exists, so it has a way to run without one.
        return args.Contains("--headless", StringComparer.OrdinalIgnoreCase)
            ? await RunHeadlessAsync(args, cancellation.Token)
            : RunWindowed(args);
    }

    private static async Task<int> RunHeadlessAsync(string[] args, CancellationToken cancellationToken)
    {
        // A Service started with `dotnet run` picks up appsettings.Development.json and listens on a different pipe
        // name, so the harness has to be pointable at it — otherwise the one configuration a developer actually has
        // running locally is the one it cannot talk to.
        var pipeIndex = Array.FindIndex(args, a => a.Equals("--pipe", StringComparison.OrdinalIgnoreCase));
        var options = pipeIndex >= 0 && pipeIndex + 1 < args.Length
            ? new NexusClientOptions { PipeName = args[pipeIndex + 1] }
            : new NexusClientOptions();

        var services = new ServiceCollection()
            .AddLogging(logging => logging.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information))
            .AddNexusBackend(options)
            .BuildServiceProvider();

        await using var scope = services;
        return await HeadlessHarness.RunAsync(
            services.GetRequiredService<StartupSequence>(),
            services.GetRequiredService<NexusClient>(),
            services.GetRequiredService<NexusState>(),
            args.Contains("--no-service-check", StringComparer.OrdinalIgnoreCase),
            cancellationToken);
    }

    private static int RunWindowed(string[] args)
    {
        var builder = PhotinoBlazorAppBuilder.CreateDefault(args);
        builder.Services.AddLogging(logging => logging.AddSimpleConsole(o => o.SingleLine = true));
        builder.Services.AddNexusBackend();
        builder.RootComponents.Add<App>("app");

        var app = builder.Build();

        // §3.2: a second launch never opens a window — it asks this instance to come forward, then exits.
        var guard = SingleInstanceGuard.Acquire(app.Services.GetRequiredService<ILogger<SingleInstanceGuard>>());
        if (guard is null)
        {
            return 0;
        }

        using (guard)
        {
            guard.ActivationRequested += () => app.MainWindow.SetMinimized(false).SetTopMost(true).SetTopMost(false);
            guard.ListenForActivation();

            app.MainWindow
                .SetTitle("Auris Nexus")
                .SetSize(1180, 760)
                .SetUseOsDefaultLocation(true);

            // TODO(ui): §3.5's frameless window with a custom titlebar, and §3.3's separate splash window, arrive
            // with the front end. This shell exists only to prove the back end hosts and hydrates.
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                app.MainWindow.ShowMessage("Auris Nexus", e.ExceptionObject.ToString() ?? "Unknown error");

            app.Run();
        }

        return 0;
    }
}
