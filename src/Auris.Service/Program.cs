using Auris.Service.Hosting;
using Auris.Service.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Core;
using Serilog.Events;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options => options.ServiceName = "AurisService");
builder.Services.AddAurisService(builder.Configuration);

// Logging (src/Auris.Service/CLAUDE.md §11): Microsoft.Extensions.Logging at call sites, Serilog behind it.
// Console/file levels follow log-verbosity; the Event Log sink follows event-log-verbosity and is only added
// when its source is already registered (skipped, not a startup failure, until Auris Setup registers it).
var paths = new AurisPaths(builder.Configuration[$"{AurisOptions.SectionName}:{nameof(AurisOptions.DataDirectory)}"]);

// Single-instance guard (§7 step 0), before the host is even built: no hosted service starts, nothing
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
Log.Logger = LogFileSinkBinder.BuildLogger(paths, levelSwitch, initialLogSettings.LogRetentionDays, initialLogSettings.LogMaxFileSizeMb, initialLogSettings.EventLogVerbosity);
builder.Services.AddSerilog();

builder.Build().Run();
