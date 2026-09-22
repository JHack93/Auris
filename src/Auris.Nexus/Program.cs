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
            ? await RunHeadlessAsync(cancellation.Token)
            : RunWindowed(args);
    }

    private static async Task<int> RunHeadlessAsync(CancellationToken cancellationToken)
    {
        var services = new ServiceCollection()
            .AddLogging(logging => logging.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information))
            .AddNexusBackend()
            .BuildServiceProvider();

        await using var scope = services;
        return await HeadlessHarness.RunAsync(
            services.GetRequiredService<StartupSequence>(),
            services.GetRequiredService<NexusClient>(),
            services.GetRequiredService<NexusState>(),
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
