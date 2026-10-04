using System.Text.Json;
using Auris.Nexus.Firmware;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Updates;

/// <summary>
/// What the last successful check found, kept between runs in <c>update-cache.json</c> beside Nexus's settings, so a
/// check interval longer than one run (daily, weekly…) still knows the latest releases. Only the releases updates are
/// read from — the newest app, Pod firmware and packages releases — and the packages index. A cache can say "nothing
/// new" on its own; "something new" is confirmed online before it is offered (<see cref="UpdateChecker"/>).
/// Unreadable means empty; a write failure is logged and forgotten.
/// </summary>
public sealed class UpdateCache(string filePath, ILogger<UpdateCache> logger)
{
    private static readonly JsonSerializerOptions FileOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string DefaultFilePath { get; } = Path.Combine(Hosting.BuildIdentity.LocalFolder, "update-cache.json");

    public UpdateCacheData Load()
    {
        try
        {
            if (File.Exists(filePath))
            {
                return JsonSerializer.Deserialize<UpdateCacheData>(File.ReadAllText(filePath), FileOptions) ?? new UpdateCacheData();
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Could not read {Path}; starting without known releases", filePath);
        }

        return new UpdateCacheData();
    }

    public void Save(UpdateCacheData data)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            var temporary = filePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(data, FileOptions));
            File.Move(temporary, filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Couldn't save the known releases ({Path})", filePath);
        }
    }
}

public sealed record UpdateCacheData
{
    /// <summary>When releases were last read from GitHub successfully; what the check interval counts from.</summary>
    public DateTimeOffset? LastSuccessfulCheck { get; init; }

    /// <summary>The releases updates are read from, as GitHub listed them.</summary>
    public IReadOnlyList<GitHubRelease> Releases { get; init; } = [];

    public PackageIndex? Packages { get; init; }
}
