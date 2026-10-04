using System.Globalization;

namespace Auris.Contracts.Pipe;

/// <summary>
/// How much a log records. Values and order match Serilog's <c>LogEventLevel</c> one to one (Verbose = 0 … Fatal = 5), so
/// a component using Serilog converts with a plain cast; a test in each such component pins that alignment.
/// </summary>
public enum LogVerbosity
{
    Verbose,
    Debug,
    Information,
    Warning,
    Error,
    Fatal,
}

/// <summary>
/// The logging settings Auris Service and Auris Nexus both have, declared once (docs/root/05-interoperability.md §5.2, "Mirrored
/// settings"). Each component stores its own value — Service in <c>settings.json</c>, Nexus in its local file — and
/// applies it to its own log, so either one keeps logging correctly while the other is unreachable. Nexus shows each
/// pair as one row and writes both; Service's value is the authoritative one it converges to. Keys, defaults, ranges
/// and descriptions live here so the two can never drift apart; each side builds its own settings from these.
/// </summary>
public static class LoggingSettings
{
    public const string VerbosityKey = "log-verbosity";
    public const LogVerbosity DefaultVerbosity = LogVerbosity.Information;
    public const string VerbosityDescription = "How much detail is written to the log files.";

    public const string RetentionDaysKey = "log-retention-days";
    public const int DefaultRetentionDays = 14;
    public const int MinRetentionDays = 1;
    public const int MaxRetentionDays = 365;
    public const string RetentionDaysDescription = "Log files older than this many days are deleted.";

    /// <summary>A developer setting (<see cref="SettingInfo.IsDeveloperTool"/>): a user only ever needs "more or less".</summary>
    public const string MaxFileSizeKey = "log-max-file-size-mb";
    public const int DefaultMaxFileSizeMb = 10;
    public const int MinMaxFileSizeMb = 1;
    public const int MaxMaxFileSizeMb = 1000;
    public const string MaxFileSizeDescription = "Start a new log file once the current one reaches this size, in MB.";

    public static IReadOnlyList<string> VerbosityNames { get; } =
        Enum.GetNames<LogVerbosity>().Select(name => name.ToLowerInvariant()).ToArray();

    /// <summary>Accepts a level name in any case; rejects numbers, which <see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)"/> would otherwise take.</summary>
    public static bool TryParseVerbosity(string value, out LogVerbosity level) =>
        Enum.TryParse(value, ignoreCase: true, out level) && Enum.IsDefined(level) && !int.TryParse(value, out _);

    public static string Format(LogVerbosity level) => level.ToString().ToLowerInvariant();

    public static bool TryParseRetentionDays(string value, out int days) =>
        TryParseInRange(value, MinRetentionDays, MaxRetentionDays, out days);

    public static bool TryParseMaxFileSizeMb(string value, out int megabytes) =>
        TryParseInRange(value, MinMaxFileSizeMb, MaxMaxFileSizeMb, out megabytes);

    private static bool TryParseInRange(string value, int min, int max, out int result)
    {
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result) && result >= min && result <= max)
        {
            return true;
        }

        result = 0;
        return false;
    }
}
