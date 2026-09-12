using Auris.Service.Settings;
using Microsoft.Extensions.Hosting;
using Serilog.Core;
using Serilog.Events;

namespace Auris.Service.Hosting;

/// <summary>Applies the <c>log-verbosity</c> setting to Serilog at startup and on every in-process change (§3.8, §11).</summary>
public sealed class LogVerbosityBinder(ISettingsManager settings, LoggingLevelSwitch levelSwitch) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        Apply(settings.Current);
        settings.Changed += Apply;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        settings.Changed -= Apply;
        return Task.CompletedTask;
    }

    private void Apply(ServiceSettings current) =>
        levelSwitch.MinimumLevel = current.LogVerbosity switch
        {
            LogVerbosity.Verbose => LogEventLevel.Verbose,
            LogVerbosity.Debug => LogEventLevel.Debug,
            LogVerbosity.Warning => LogEventLevel.Warning,
            LogVerbosity.Error => LogEventLevel.Error,
            LogVerbosity.Fatal => LogEventLevel.Fatal,
            _ => LogEventLevel.Information,
        };
}
