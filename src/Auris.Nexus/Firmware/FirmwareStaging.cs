using System.Security.Cryptography;

namespace Auris.Nexus.Firmware;

/// <summary>A downloaded image that does not match its release's published checksum: never handed to Service.</summary>
public sealed class FirmwareChecksumException(string message) : Exception(message);

/// <summary>
/// Where Nexus puts a firmware image for Service to read (src/Auris.Nexus/CLAUDE.md §11): a path, never a blob over the
/// pipe. The folder is <c>firmware\</c> inside the data directory of the Service Nexus is connected to — as
/// <c>describe-environment</c> reports it — so it follows the connection target: <c>%ProgramData%\Auris\firmware</c> for
/// an installed Service, whose ACL Auris Setup provisions, and the development data directory for a Service under
/// <c>dotnet run</c> (§3.6).
/// </summary>
public static class FirmwareStaging
{
    public const string FolderName = "firmware";

    public static string Folder(string serviceDataDirectory) => Path.Combine(serviceDataDirectory, FolderName);

    /// <summary>
    /// The SHA-256 a release's <c>SHA256SUMS.txt</c> publishes for <paramref name="fileName"/> (the <c>sha256sum</c>
    /// format build-pod-release.ps1 writes: hex, two spaces, name), or null when it lists no such file.
    /// </summary>
    public static string? ExpectedHash(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*').Equals(fileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0].ToLowerInvariant();
            }
        }

        return null;
    }

    /// <summary>Lowercase hex SHA-256 of a file.</summary>
    public static async Task<string> HashAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    /// <summary>Throws unless the file at <paramref name="path"/> is exactly what the checksums publish for <paramref name="fileName"/>.</summary>
    public static async Task VerifyAsync(string path, string sums, string fileName, CancellationToken cancellationToken = default)
    {
        var expected = ExpectedHash(sums, fileName)
            ?? throw new FirmwareChecksumException($"The release's checksums do not list {fileName}.");
        var actual = await HashAsync(path, cancellationToken);
        if (!actual.Equals(expected, StringComparison.Ordinal))
        {
            throw new FirmwareChecksumException($"{fileName} does not match its published checksum.");
        }
    }
}
