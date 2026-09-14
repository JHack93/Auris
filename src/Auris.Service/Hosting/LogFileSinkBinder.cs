using Auris.Service.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Auris.Service.Hosting;

/// <summary>
/// Rebuilds the whole Serilog pipeline live when <c>log-retention-days</c> or <c>log-max-file-size-mb</c> change
/// (§3.8.1) — Serilog's file sink cannot change these on its own, so a fresh pipeline is built and swapped into
/// <see cref="Log.Logger"/>, which the Microsoft.Extensions.Logging provider registered by
/// <c>AddSerilog()</c> reads dynamically on every call, not just once at startup.
/// </summary>
public sealed class LogFileSinkBinder(ISettingsManager settings, LoggingLevelSwitch levelSwitch, AurisPaths paths, ILogger<LogFileSinkBinder> logger)
    : IHostedService
{
    private int _retentionDays;
    private int _maxFileSizeMb;

    /// <summary>
    /// The one place the pipeline shape is described, used identically for the initial build (Program.cs, before
    /// the host — and Settings Manager with it — exists) and every later rebuild here.
    /// </summary>
    public static Serilog.ILogger BuildLogger(AurisPaths paths, LoggingLevelSwitch levelSwitch, int retentionDays, int maxFileSizeMb) =>
        new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .Enrich.FromLogContext()
            .WriteTo.Console(levelSwitch: levelSwitch)
            .WriteTo.File(
                Path.Combine(paths.LogsDirectory, "service-.log"),
                levelSwitch: levelSwitch,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: retentionDays,
                fileSizeLimitBytes: (long)maxFileSizeMb * 1024 * 1024,
                shared: true)
            .CreateLogger();

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Must match exactly what Program.cs built the very first pipeline with, so Apply below reconciles it
        // against whatever settings.json actually loaded to (only rebuilding if that differs from the default).
        var initial = new ServiceSettings();
        _retentionDays = initial.LogRetentionDays;
        _maxFileSizeMb = initial.LogMaxFileSizeMb;

        settings.Changed += Apply;
        Apply(settings.Current);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        settings.Changed -= Apply;
        return Task.CompletedTask;
    }

    private void Apply(ServiceSettings current)
    {
        if (current.LogRetentionDays == _retentionDays && current.LogMaxFileSizeMb == _maxFileSizeMb)
        {
            return;
        }

        _retentionDays = current.LogRetentionDays;
        _maxFileSizeMb = current.LogMaxFileSizeMb;

        var rebuilt = BuildLogger(paths, levelSwitch, _retentionDays, _maxFileSizeMb);
        var previous = Log.Logger;
        Log.Logger = rebuilt;
        logger.LogInformation("Log file sink rebuilt: retention {RetentionDays}d, max size {MaxFileSizeMb}MB", _retentionDays, _maxFileSizeMb);
        (previous as IDisposable)?.Dispose();
    }
}
