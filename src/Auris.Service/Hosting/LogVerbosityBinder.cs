using Auris.Service.Settings;
using Microsoft.Extensions.Hosting;
using Serilog.Core;

namespace Auris.Service.Hosting;

/// <summary>Applies the <c>log-verbosity</c> setting to Serilog at startup and on every in-process change (docs/service/03-macro-architecture.md §3.8, docs/service/11-logging.md §11).</summary>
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

    private void Apply(ServiceSettings current) => levelSwitch.MinimumLevel = current.LogVerbosity.ToLogEventLevel();
}
