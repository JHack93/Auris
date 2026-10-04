using Auris.Service.Hosting;
using Auris.Service.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Serilog;
using Serilog.Core;
using Serilog.Events;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options => options.ServiceName = "AurisService");
builder.Services.AddAurisService(builder.Configuration);

// SCM checkpoint reporting (docs/service/08-shutdown.md §8): only meaningful under a real Windows Service, where AddWindowsService above
// already registered the framework's WindowsServiceLifetime as IHostLifetime — AurisServiceLifetime replaces it
// with a subclass exposing the same instance as IShutdownCheckpoint, so callers always get one live object.
// AddAurisService already registered a no-op IShutdownCheckpoint for every other case (dev console, tests).
if (WindowsServiceHelpers.IsWindowsService())
{
    builder.Services.AddSingleton<AurisServiceLifetime>();
    builder.Services.Replace(ServiceDescriptor.Singleton<IHostLifetime>(sp => sp.GetRequiredService<AurisServiceLifetime>()));
    builder.Services.Replace(ServiceDescriptor.Singleton<IShutdownCheckpoint>(sp => sp.GetRequiredService<AurisServiceLifetime>()));
}

// Logging (docs/service/11-logging.md §11): Microsoft.Extensions.Logging at call sites, Serilog behind it.
// Console/file levels follow log-verbosity; the Event Log sink follows event-log-verbosity and is only added
// when its source is already registered (skipped, not a startup failure, until Auris Setup registers it).
var paths = new AurisPaths(builder.Configuration[$"{AurisOptions.SectionName}:{nameof(AurisOptions.DataDirectory)}"]);

// Single-instance guard (docs/service/07-startup.md §7 step 0), before the host is even built: no hosted service starts, nothing
// touches the data directory, and the Service Control Manager sees a failure rather than a clean stop.
if (!SingleInstanceGuard.TryAcquire(paths.Root, out var lockHandle, out var lockError))
{
    Console.Error.WriteLine($"FATAL: {lockError}");
    Environment.Exit(1);
    return;
}

builder.Services.AddSingleton(lockHandle!);

var levelSwitch = new LoggingLevelSwitch(LogEventLevel.Information);
builder.Services.AddSingleton(levelSwitch);
builder.Services.AddHostedService<LogVerbosityBinder>();
builder.Services.AddHostedService<LogFileSinkBinder>();

// Built with the ServiceSettings record's own defaults — settings.json isn't loaded yet at this point (Settings
// Manager hasn't started), so LogFileSinkBinder reconciles this against the real loaded values once it does.
var initialLogSettings = new ServiceSettings();
LogFileSinkBinder.EnableSelfLog(paths);
Log.Logger = LogFileSinkBinder.BuildLogger(paths, levelSwitch, initialLogSettings.LogRetentionDays, initialLogSettings.LogMaxFileSizeMb, initialLogSettings.EventLogVerbosity);
builder.Services.AddSerilog();

// docs/service/11-logging.md §11: a crash is the one event a log exists for. Unhandled exceptions — on any thread, or from a task nobody awaited
// — are written before the process goes, and the pipeline is flushed on every way out, a failed start included.
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
    Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception (terminating: {Terminating})", e.IsTerminating);
TaskScheduler.UnobservedTaskException += (_, e) =>
    Log.Error(e.Exception, "Unobserved task exception");

try
{
    builder.Build().Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Auris Service terminated unexpectedly");
    throw;
}
finally
{
    Log.CloseAndFlush();
}
