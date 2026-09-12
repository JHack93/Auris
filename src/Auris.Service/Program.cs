using Auris.Service.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Core;
using Serilog.Events;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options => options.ServiceName = "Auris Service");
builder.Services.AddAurisService(builder.Configuration);

// Logging (src/Auris.Service/CLAUDE.md §11): Microsoft.Extensions.Logging at call sites, Serilog behind it.
// The file sink level follows the runtime log-verbosity setting; Windows Event Log sink is still to do.
var paths = new AurisPaths(builder.Configuration[$"{AurisOptions.SectionName}:{nameof(AurisOptions.DataDirectory)}"]);
var levelSwitch = new LoggingLevelSwitch(LogEventLevel.Information);
builder.Services.AddSingleton(levelSwitch);
builder.Services.AddHostedService<LogVerbosityBinder>();
builder.Services.AddSerilog(logger => logger
    .MinimumLevel.Verbose()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
    .Enrich.FromLogContext()
    .WriteTo.Console(levelSwitch: levelSwitch)
    .WriteTo.File(
        Path.Combine(paths.LogsDirectory, "service-.log"),
        levelSwitch: levelSwitch,
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14, // provisional — retention is an open item (§14)
        shared: true));

builder.Build().Run();
