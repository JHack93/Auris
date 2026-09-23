using Auris.Nexus.Client;
using Auris.Nexus.Components;
using Auris.Nexus.Headless;
using Auris.Nexus.Hosting;
using Auris.Nexus.Settings;
using Auris.Nexus.Startup;
using Auris.Nexus.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Photino.Blazor;
using Serilog;

namespace Auris.Nexus;

public static class Program
{
    // Deliberately not `async Task<int> Main`. For an async Main the compiler emits its own synthetic entry point,
    // and [STAThread] stays on the user method where the runtime never looks — the process starts MTA. WebView2
    // needs an STA UI thread; on an MTA one its environment is simply never created, so the window opens and stays
    // blank with no error anywhere. That, not the WebView2 runtime, is what kept the UI from painting.
    [STAThread]
    public static int Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        // §10: the log exists before anything else runs, so nothing between here and the settings file loading goes
        // unrecorded, and a crash anywhere — any thread, or a task nobody awaited — is written before the process goes.
        using var logging = new NexusLogging(NexusLogging.DefaultLogsDirectory);
        logging.Start();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Serilog.Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception (terminating: {Terminating})", e.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, e) =>
            Serilog.Log.Error(e.Exception, "Unobserved task exception");

        try
        {
            // The back end can be exercised without a window, which is how it was finished and tested before any
            // screen existed (README). It stays, because a pipe problem is far easier to diagnose without a UI in the way.
            return args.Contains("--headless", StringComparer.OrdinalIgnoreCase)
                ? RunHeadlessAsync(args, logging, cancellation.Token).GetAwaiter().GetResult()
                : RunWindowed(args, logging);
        }
        catch (Exception ex)
        {
            Serilog.Log.Fatal(ex, "Auris Nexus terminated unexpectedly");
            throw;
        }
    }

    private static async Task<int> RunHeadlessAsync(string[] args, NexusLogging logging, CancellationToken cancellationToken)
    {
        // A Service started with `dotnet run` picks up appsettings.Development.json and listens on a different pipe
        // name, so the harness has to be pointable at it — otherwise the one configuration a developer actually has
        // running locally is the one it cannot talk to.
        var options = OptionsFrom(args);

        var services = new ServiceCollection()
            .AddLogging(UseSerilog)
            .AddNexusBackend(options)
            .BuildServiceProvider();

        await using var scope = services;
        logging.Follow(services.GetRequiredService<LocalSettingsStore>());
        return await HeadlessHarness.RunAsync(
            services.GetRequiredService<StartupSequence>(),
            services.GetRequiredService<NexusClient>(),
            services.GetRequiredService<NexusState>(),
            SkipServiceStart(args),
            cancellationToken);
    }

    private static int RunWindowed(string[] args, NexusLogging logging)
    {
        var builder = PhotinoBlazorAppBuilder.CreateDefault(args);
        builder.Services.AddLogging(UseSerilog);
        builder.Services.AddNexusBackend(OptionsFrom(args));
        builder.Services.AddNexusUi();
        builder.RootComponents.Add<App>("#app");

        var app = builder.Build();

        // §3.2: a second launch never opens a window — it asks this instance to come forward, then exits.
        var guard = SingleInstanceGuard.Acquire(app.Services.GetRequiredService<ILogger<SingleInstanceGuard>>());
        if (guard is null)
        {
            return 0;
        }

        using (guard)
        {
            var window = app.Services.GetRequiredService<NexusWindow>();
            var settings = app.Services.GetRequiredService<LocalSettingsStore>();
            logging.Follow(settings);
            window.Attach(app.MainWindow);

            // The same developer switch the headless harness takes, for a Service started with `dotnet run` that the
            // SCM has never heard of (README). Without it the windowed app cannot be pointed at a development Service
            // at all: the "is AurisService running?" step fails before the pipe is ever tried.
            app.Services.GetRequiredService<StartupSequence>().SkipServiceStart = SkipServiceStart(args);

            guard.ActivationRequested += () => app.MainWindow.SetMinimized(false).SetTopMost(true).SetTopMost(false);
            guard.ListenForActivation();

            app.MainWindow
                .SetTitle("Auris Nexus")
                // §3.5: the native chrome is hidden and replaced by the custom titlebar. Everything that chrome
                // used to do — move, minimise, maximise, close — is now Components/TitleBar.razor's, through
                // NexusWindow.
                .SetChromeless(true)
                // §3.3: the window opens at splash size and grows into the main window once startup succeeds.
                // Photino.Blazor hosts one Blazor window, so this is one window playing both parts rather than a
                // splash window and a main window — see Hosting/NexusWindow.cs, which owns that transition.
                .SetSize(NexusWindow.SplashWidth, NexusWindow.SplashHeight)
                .SetResizable(false)
                .SetUseOsDefaultLocation(false)
                .SetUseOsDefaultSize(false)
                .Center();

            // §3.5: devtools and the browser context menu are for a developer, and Debug is exactly where the
            // distinction between "ordinary debugging" and "a developer surface" collapses — unlike Service, Nexus
            // has no reason to keep them apart, so the plain Debug/Release conditional is the right gate here.
#if DEBUG
            app.MainWindow.SetDevToolsEnabled(true).SetContextMenuEnabled(true);

            // `--devtools-port N` exposes the WebView over the Chrome DevTools Protocol, so the running UI can be
            // inspected and driven from outside (DOM, console, screenshots) — how the UI debug pass is done. It has
            // to go through Photino: the WebView2 environment variable for extra browser arguments is overridden by
            // the arguments Photino passes itself. Debug only, like the in-window devtools above.
            var devtoolsPortIndex = Array.FindIndex(args, a => a.Equals("--devtools-port", StringComparison.OrdinalIgnoreCase));
            if (devtoolsPortIndex >= 0 && devtoolsPortIndex + 1 < args.Length && int.TryParse(args[devtoolsPortIndex + 1], out var devtoolsPort))
            {
                app.MainWindow.SetBrowserControlInitParameters($"--remote-debugging-port={devtoolsPort}");
            }
#else
            app.MainWindow.SetDevToolsEnabled(false).SetContextMenuEnabled(false);
#endif

            // The splash is the root route, which is what the host loads, so there is no start-URL to set: §3.3's
            // sequence runs there and navigates on to the Dashboard when it succeeds. Photino resolves StartUrl as
            // a file path rather than a Blazor route, so pointing it at "/splash" would 404 before the router ran.

            // After the log handler registered in Main, so the exception is on disk before the message box blocks.
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                app.MainWindow.ShowMessage("Auris Nexus", e.ExceptionObject.ToString() ?? "Unknown error");

            app.Run();

            // §10: where the window ended up, saved once on the way out rather than on every frame of a drag.
            window.SaveBoundsAsync(settings).GetAwaiter().GetResult();
        }

        return 0;
    }

    /// <summary>
    /// §10: every <c>ILogger&lt;T&gt;</c> goes to the static Serilog pipeline <see cref="NexusLogging"/> owns (and rebuilds
    /// when the logging settings change). Through <c>AddLogging</c>, not <c>AddSerilog</c> on the service collection:
    /// the latter registers a logger factory but not <c>ILogger&lt;T&gt;</c> itself, which is how the headless path
    /// first failed to start. The pipeline outlives the container, so the container must not dispose it.
    /// </summary>
    private static void UseSerilog(ILoggingBuilder logging) => logging.ClearProviders().AddSerilog(dispose: false);

    /// <summary>
    /// A Debug build skips the SCM step on its own (§3.6); any build can still be told to with the explicit switch,
    /// e.g. a Dev-Release pointed at a development Service.
    /// </summary>
    private static bool SkipServiceStart(string[] args) =>
        BuildIdentity.SkipServiceStartByDefault || args.Contains("--no-service-check", StringComparer.OrdinalIgnoreCase);

    private static NexusClientOptions OptionsFrom(string[] args)
    {
        var pipeIndex = Array.FindIndex(args, a => a.Equals("--pipe", StringComparison.OrdinalIgnoreCase));
        return pipeIndex >= 0 && pipeIndex + 1 < args.Length
            ? new NexusClientOptions { PipeName = args[pipeIndex + 1] }
            : new NexusClientOptions();
    }
}



