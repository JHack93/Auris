using System.Globalization;
using Auris.Contracts.Pipe;
using Auris.Nexus.Settings;
using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Nexus's own log file (docs/nexus/10-settings-logs.md §10): <c>%LocalAppData%\Auris\Nexus\logs\nexus-YYYYMMDD.log</c>
/// (<c>Nexus.Debug</c> for a Debug build, docs/nexus/03-lifecycle.md §3.6), written through Serilog behind Microsoft.Extensions.Logging exactly as
/// Auris Service does. Detail, retention and file size come from the mirrored logging settings (docs/root/05-interoperability.md §5.2); the level
/// applies live through a switch, and the other two rebuild the pipeline, since Serilog's file sink cannot change them
/// on its own.
///
/// Blazor reports a component's unhandled exception through the same logging abstraction, so a renderer failure — the
/// kind that leaves a window looking alive but ignoring clicks — lands here too, not only in the browser console.
/// </summary>
public sealed class NexusLogging : IDisposable
{
    public const string SelfLogFileName = "serilog-selflog.txt";

    private readonly LoggingLevelSwitch _level = new(LogEventLevel.Information);
    private readonly Lock _gate = new();
    private LocalSettingsStore? _store;
    private int _retentionDays = LoggingSettings.DefaultRetentionDays;
    private int _maxFileSizeMb = LoggingSettings.DefaultMaxFileSizeMb;
    private StreamWriter? _selfLog;

    public NexusLogging(string logsDirectory)
    {
        LogsDirectory = logsDirectory;
    }

    public static string DefaultLogsDirectory { get; } =
        Path.Combine(Path.GetDirectoryName(LocalSettingsStore.DefaultFilePath)!, "logs");

    public string LogsDirectory { get; }

    public LogEventLevel MinimumLevel => _level.MinimumLevel;

    /// <summary>
    /// Installs the pipeline as <see cref="Log.Logger"/> on the shipped defaults. Called first thing in Main, before any
    /// settings are read, so that nothing between process start and the settings file loading goes unrecorded.
    /// </summary>
    public void Start()
    {
        EnableSelfLog();
        Log.Logger = Build();
    }

    /// <summary>Applies the stored values now, and follows every later change to them.</summary>
    public void Follow(LocalSettingsStore store)
    {
        _store = store;
        store.SettingChanged += OnSettingChanged;
        store.Loaded += OnLoaded;
        Apply(store);
    }

    private void OnLoaded()
    {
        if (_store is not null)
        {
            Apply(_store);
        }
    }

    private void OnSettingChanged(SettingInfo setting)
    {
        if (_store is not null && MirroredSettings.IsLocalMirror(setting.Key))
        {
            Apply(_store);
        }
    }

    private void Apply(LocalSettingsStore store)
    {
        _level.MinimumLevel = LoggingSettings.TryParseVerbosity(store.Get(LocalSettingsCatalog.LogVerbosityKey), out var verbosity)
            ? ToSerilog(verbosity)
            : ToSerilog(LoggingSettings.DefaultVerbosity);

        var days = Integer(store, LocalSettingsCatalog.LogRetentionDaysKey, LoggingSettings.DefaultRetentionDays);
        var megabytes = Integer(store, LocalSettingsCatalog.LogMaxFileSizeKey, LoggingSettings.DefaultMaxFileSizeMb);

        lock (_gate)
        {
            if (days == _retentionDays && megabytes == _maxFileSizeMb)
            {
                return;
            }

            _retentionDays = days;
            _maxFileSizeMb = megabytes;
            var previous = Log.Logger;
            Log.Logger = Build();
            (previous as IDisposable)?.Dispose();
        }

        Log.Information("Nexus log pipeline rebuilt: retention {RetentionDays}d, max size {MaxFileSizeMb}MB", days, megabytes);
    }

    /// <summary>
    /// <see cref="LogVerbosity"/> (Auris.Contracts) has Serilog's values in Serilog's order, so this is a cast;
    /// <c>NexusLoggingTests</c> pins the alignment.
    /// </summary>
    public static LogEventLevel ToSerilog(LogVerbosity verbosity) => (LogEventLevel)verbosity;

    private Serilog.ILogger Build() =>
        new LoggerConfiguration()
            .MinimumLevel.ControlledBy(_level)
            // The framework is noisy below Warning; its errors — a Blazor component's unhandled exception among them —
            // are Error and above, so they always get through.
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.Console(outputTemplate: "{Level:u3}: {SourceContext} {Message:lj}{NewLine}{Exception}")
            .WriteTo.File(
                Path.Combine(LogsDirectory, "nexus-.log"),
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: (long)_maxFileSizeMb * 1024 * 1024,
                // Roll, never stop: without this the sink silently stops writing at the size limit until the next day.
                rollOnFileSizeLimit: true,
                // Retention is by age, as the setting says. Serilog's count limit defaults to 31 when not given, and would
                // count size-rolled files against the days — so it is disabled explicitly.
                retainedFileCountLimit: null,
                retainedFileTimeLimit: TimeSpan.FromDays(_retentionDays),
                // A second Nexus in another login session writes to its own profile; within one session there is only
                // ever one instance (docs/nexus/03-lifecycle.md §3.2). Shared anyway, so a lingering process on its way out never blocks the new one.
                shared: true)
            .CreateLogger();

    /// <summary>
    /// Serilog never throws from a sink: a file it cannot write simply stops receiving events, silently. Its self-log is
    /// the only place that is ever reported, so it goes to a small file beside the logs.
    /// </summary>
    private void EnableSelfLog()
    {
        try
        {
            Directory.CreateDirectory(LogsDirectory);
            var stream = new FileStream(Path.Combine(LogsDirectory, SelfLogFileName), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _selfLog = new StreamWriter(stream) { AutoFlush = true };
            SelfLog.Enable(TextWriter.Synchronized(_selfLog));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SelfLog.Enable(Console.Error);
        }
    }

    private static int Integer(LocalSettingsStore store, string key, int fallback) =>
        int.TryParse(store.Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    public void Dispose()
    {
        if (_store is not null)
        {
            _store.SettingChanged -= OnSettingChanged;
            _store.Loaded -= OnLoaded;
        }

        Log.CloseAndFlush();
        SelfLog.Disable();
        _selfLog?.Dispose();
    }
}
