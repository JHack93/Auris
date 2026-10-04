using Auris.Contracts.Pipe;
using Auris.Service.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Auris.Service.Hosting;

/// <summary>
/// Rebuilds the whole Serilog pipeline live when <c>log-retention-days</c>, <c>log-max-file-size-mb</c> or
/// <c>event-log-verbosity</c> change (docs/service/03-macro-architecture.md §3.8.1) — Serilog's file and Event Log sinks cannot change these on their
/// own, so a fresh pipeline is built and swapped into <see cref="Log.Logger"/>, which the
/// Microsoft.Extensions.Logging provider registered by <c>AddSerilog()</c> reads dynamically on every call, not
/// just once at startup.
/// </summary>
public sealed class LogFileSinkBinder(ISettingsManager settings, LoggingLevelSwitch levelSwitch, AurisPaths paths, ILogger<LogFileSinkBinder> logger)
    : IHostedService
{
    /// <summary>Must match the source Auris Setup registers at install time (docs/service/11-logging.md §11, docs/service/12-naming-notes.md §12) — the service name.</summary>
    private const string EventLogSourceName = "AurisService";

    /// <summary>
    /// Whether the Event Log sink is actually active (docs/service/21-pipe-surface-audit.md §21). <c>event-log-verbosity</c> is readable and settable either
    /// way, but has no effect at all while the sink is off — so a client showing that setting without this would be
    /// showing a control that does nothing. Read live: Auris Setup may register the source between runs.
    /// </summary>
    public static bool EventLogSourceRegistered => WritesEventLog && IsEventLogSourceRegistered(EventLogSourceName);

    /// <summary>
    /// Only a real Windows service writes to the Event Log. The source is the installed service's name, so a
    /// Service run from a console — a Development one beside an installed release (docs/service/07-startup.md §7 step 0) — would otherwise
    /// write entries indistinguishable from the installed one's in Event Viewer. Its file log is its own already.
    /// </summary>
    private static bool WritesEventLog => WindowsServiceHelpers.IsWindowsService();

    private int _retentionDays;
    private int _maxFileSizeMb;
    private LogVerbosity _eventLogVerbosity;

    /// <summary>
    /// The one place the pipeline shape is described, used identically for the initial build (Program.cs, before
    /// the host — and Settings Manager with it — exists) and every later rebuild here. The Event Log sink is added
    /// only if its source is already registered (docs/service/11-logging.md §11) — reading that registration needs no elevation, but creating
    /// it does, so this never attempts to create it and never fails when it's absent (expected before install).
    /// </summary>
    public static Serilog.ILogger BuildLogger(AurisPaths paths, LoggingLevelSwitch levelSwitch, int retentionDays, int maxFileSizeMb, LogVerbosity eventLogVerbosity)
    {
        var configuration = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .Enrich.FromLogContext()
            .WriteTo.Console(levelSwitch: levelSwitch)
            .WriteTo.File(
                Path.Combine(paths.LogsDirectory, "service-.log"),
                levelSwitch: levelSwitch,
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: (long)maxFileSizeMb * 1024 * 1024,
                // Without this, reaching the size limit does not roll — the sink silently stops writing until the
                // next day, which is how a busy day used to lose the rest of its log.
                rollOnFileSizeLimit: true,
                // log-retention-days means days: files older than that go. The count limit is disabled explicitly,
                // because Serilog applies a default of 31 when it is not given, and it would count size-rolled files
                // against the "days" the user chose.
                retainedFileCountLimit: null,
                retainedFileTimeLimit: TimeSpan.FromDays(retentionDays),
                shared: true);

        var eventLogRegistered = WritesEventLog && IsEventLogSourceRegistered(EventLogSourceName);
        if (eventLogRegistered)
        {
            configuration = configuration.WriteTo.EventLog(
                EventLogSourceName,
                manageEventSource: false,
                restrictedToMinimumLevel: eventLogVerbosity.ToLogEventLevel());
        }

        var built = configuration.CreateLogger();
        if (!WritesEventLog)
        {
            built.Information("Not running as a Windows service — Event Log sink disabled for this run, so entries never mix with an installed Auris Service's");
        }
        else if (!eventLogRegistered)
        {
            built.Information("Windows Event Log source {Source} is not registered — Event Log sink disabled for this run (registered by Auris Setup at install time)", EventLogSourceName);
        }

        return built;
    }

    /// <summary>
    /// Serilog never throws from a sink: a log file it cannot open or write simply stops receiving events, with
    /// nothing said anywhere. Its self-log is the one place that failure is reported, so it goes to a small file
    /// beside the logs — the first thing to read when a log has gone quiet. Best-effort by nature: if even this file
    /// cannot be opened, there is nowhere left to say so.
    /// </summary>
    public static void EnableSelfLog(AurisPaths paths) => SerilogSelfLog.EnableTo(paths.LogsDirectory);

    /// <summary>
    /// <see cref="System.Diagnostics.EventLog.SourceExists(string)"/> enumerates every log on the machine and
    /// throws <see cref="System.Security.SecurityException"/> if any one of them (e.g. Security) isn't readable
    /// under the caller's account — which the least-privilege virtual service account (docs/service/10-security.md §10.7) is not. Auris
    /// Setup registers the source under the standard Application log (docs/service/11-logging.md §11), so a direct registry read there is
    /// both narrower and something the Event Log service itself keeps world-readable, and any failure to read it
    /// — permissions, a locked-down environment — is treated the same as "not registered", never as a startup fault.
    /// </summary>
    private static bool IsEventLogSourceRegistered(string source)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\EventLog\Application\{source}");
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Must match exactly what Program.cs built the very first pipeline with, so Apply below reconciles it
        // against whatever settings.json actually loaded to (only rebuilding if that differs from the default).
        var initial = new ServiceSettings();
        _retentionDays = initial.LogRetentionDays;
        _maxFileSizeMb = initial.LogMaxFileSizeMb;
        _eventLogVerbosity = initial.EventLogVerbosity;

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
        if (current.LogRetentionDays == _retentionDays && current.LogMaxFileSizeMb == _maxFileSizeMb && current.EventLogVerbosity == _eventLogVerbosity)
        {
            return;
        }

        _retentionDays = current.LogRetentionDays;
        _maxFileSizeMb = current.LogMaxFileSizeMb;
        _eventLogVerbosity = current.EventLogVerbosity;

        var rebuilt = BuildLogger(paths, levelSwitch, _retentionDays, _maxFileSizeMb, _eventLogVerbosity);
        var previous = Log.Logger;
        Log.Logger = rebuilt;
        logger.LogInformation(
            "Log sink pipeline rebuilt: retention {RetentionDays}d, max size {MaxFileSizeMb}MB, event log verbosity {EventLogVerbosity}",
            _retentionDays, _maxFileSizeMb, _eventLogVerbosity);
        (previous as IDisposable)?.Dispose();
    }
}
