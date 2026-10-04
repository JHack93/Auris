using System.Windows;
using Auris.Nexus.Client;
using Auris.Nexus.Headless;
using Auris.Nexus.Hosting;
using Auris.Nexus.Settings;
using Auris.Nexus.Startup;
using Auris.Nexus.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace Auris.Nexus;

public static class Program
{
    // Deliberately not `async Task<int> Main`. For an async Main the compiler emits its own synthetic entry point,
    // and [STAThread] stays on the user method where the runtime never looks — the process starts MTA. WPF and
    // WebView2 both need an STA UI thread; under the previous host an MTA one left the window blank with no error
    // anywhere (docs/nexus/02-stack.md §2).
    [STAThread]
    public static int Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        // docs/nexus/10-settings-logs.md §10: the log exists before anything else runs, so nothing between here and the settings file loading goes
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

    /// <summary>
    /// docs/nexus/02-stack.md §2, docs/nexus/03-lifecycle.md §3.3: one service provider for the whole app — every window's BlazorWebView resolves from it, so a second
    /// window is a second view over the same client and state, never a second copy — and a WPF application whose first
    /// window is the splash.
    /// </summary>
    private static int RunWindowed(string[] args, NexusLogging logging)
    {
#if AURIS_DEV_TOOLS
        // `--devtools-port N` exposes the WebView over the Chrome DevTools Protocol, so the running UI can be inspected
        // and driven from outside (DOM, console, screenshots) — how a UI debug pass is done. Developer builds only.
        var devtoolsPortIndex = Array.FindIndex(args, a => a.Equals("--devtools-port", StringComparison.OrdinalIgnoreCase));
        if (devtoolsPortIndex >= 0 && devtoolsPortIndex + 1 < args.Length && int.TryParse(args[devtoolsPortIndex + 1], out var devtoolsPort))
        {
            NexusWebView.AdditionalBrowserArguments = $"--remote-debugging-port={devtoolsPort}";
        }
#endif

        // docs/nexus/09-localization.md §9: before anything renders — the splash included — and on the thread that becomes the UI thread.
        var language = UiLanguage.ApplyAtStartup(LocalSettingsStore.DefaultFilePath);
        Serilog.Log.Information("UI language {Language}", language.Name);

        var collection = new ServiceCollection()
            .AddLogging(UseSerilog)
            .AddNexusBackend(OptionsFrom(args))
            .AddNexusUi();
        collection.AddWpfBlazorWebView();
        var services = collection.BuildServiceProvider();
        try
        {
            return RunApplication(args, logging, services);
        }
        finally
        {
            // NexusClient is async-disposable only, so a synchronous Dispose of the container threw on every exit. Main
            // has to stay synchronous (see its comment), hence the one blocking wait — on the thread pool, because this
            // thread still carries WPF's synchronisation context and a continuation posted back to it would never run.
            Task.Run(() => services.DisposeAsync().AsTask()).GetAwaiter().GetResult();
        }
    }

    private static int RunApplication(string[] args, NexusLogging logging, ServiceProvider services)
    {
        // docs/nexus/10-settings-logs.md §10: a Nexus relaunched to apply settings waits for the instance it replaces to let go of the lock first.
        RestartCoordinator.WaitForPreviousInstance(args, TimeSpan.FromSeconds(30));

        // docs/nexus/03-lifecycle.md §3.2: a second launch never opens a window — it asks this instance to come forward, then exits.
        var guard = SingleInstanceGuard.Acquire(services.GetRequiredService<ILogger<SingleInstanceGuard>>());
        if (guard is null)
        {
            return 0;
        }

        using (guard)
        {
            logging.Follow(services.GetRequiredService<LocalSettingsStore>());

            // Created now, not when the main window first shows it: it checks for updates as soon as the settings are
            // loaded, which must happen even when Service cannot be reached — an update may be exactly what fixes that.
            services.GetRequiredService<Updates.UpdateChecker>();

            // Likewise at once: it clears what earlier update downloads left behind.
            services.GetRequiredService<Updates.UpdateInstaller>();

            // The same developer switch the headless harness takes, for a Service started with `dotnet run` that the
            // SCM has never heard of (README).
            services.GetRequiredService<StartupSequence>().SkipServiceStart = SkipServiceStart(args);

            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var shell = services.GetRequiredService<NexusShell>();

            // An exception on the UI thread is logged first (the handler in Main covers every other thread), then shown.
            app.DispatcherUnhandledException += (_, e) =>
            {
                Serilog.Log.Fatal(e.Exception, "Unhandled exception on the UI thread");
                MessageBox.Show(e.Exception.ToString(), "Auris Nexus", MessageBoxButton.OK, MessageBoxImage.Error);
            };

            guard.ActivationRequested += shell.BringToFront;
            guard.ListenForActivation();

            app.Startup += (_, _) => shell.Start();
            app.Run();
        }

        return 0;
    }

    /// <summary>
    /// docs/nexus/10-settings-logs.md §10: every <c>ILogger&lt;T&gt;</c> goes to the static Serilog pipeline <see cref="NexusLogging"/> owns (and rebuilds
    /// when the logging settings change). Through <c>AddLogging</c>, not <c>AddSerilog</c> on the service collection:
    /// the latter registers a logger factory but not <c>ILogger&lt;T&gt;</c> itself, which is how the headless path
    /// first failed to start. The pipeline outlives the container, so the container must not dispose it.
    /// </summary>
    private static void UseSerilog(ILoggingBuilder logging) => logging.ClearProviders().AddSerilog(dispose: false);

    /// <summary>
    /// A Debug build skips the SCM step on its own (docs/nexus/03-lifecycle.md §3.6); any build can still be told to with the explicit switch,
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
