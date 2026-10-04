using Auris.Contracts.Pipe;

namespace Auris.Nexus.Settings;

/// <summary>
/// Settings that exist once for the user and twice underneath (docs/root/05-interoperability.md §5.2, "Mirrored settings"): one value in
/// Service's catalog, one in Nexus's local file, shown as a single row and written to both. Service's value is
/// authoritative — whenever Nexus sees it, the local copy is brought in line — and the local copy is what Nexus itself
/// runs on, so it keeps working while Service is unreachable. Today these are the logging settings, whose keys,
/// ranges and defaults both sides take from <see cref="LoggingSettings"/>.
/// </summary>
public static class MirroredSettings
{
    public const string LocalPrefix = "nexus.";

    /// <summary>Service key → the local key holding Nexus's own copy.</summary>
    public static IReadOnlyDictionary<string, string> ServiceToLocal { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [LoggingSettings.VerbosityKey] = LocalPrefix + LoggingSettings.VerbosityKey,
            [LoggingSettings.RetentionDaysKey] = LocalPrefix + LoggingSettings.RetentionDaysKey,
            [LoggingSettings.MaxFileSizeKey] = LocalPrefix + LoggingSettings.MaxFileSizeKey,
        };

    public static bool TryGetLocalKey(string serviceKey, out string localKey) =>
        ServiceToLocal.TryGetValue(serviceKey, out localKey!);

    public static bool IsLocalMirror(string localKey) =>
        ServiceToLocal.Values.Contains(localKey, StringComparer.OrdinalIgnoreCase);
}
