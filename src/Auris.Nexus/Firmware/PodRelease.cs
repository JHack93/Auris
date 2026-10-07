using System.Globalization;
using System.Text.RegularExpressions;

namespace Auris.Nexus.Firmware;

/// <summary>
/// A firmware version as the Pod reports it (<c>Major.Minor.Patch</c>, docs/service/16-pod-protocol.md §16.2) — what decides whether a release
/// is newer. A release's beta number is invisible to the Pod, so it never takes part (docs/nexus/11-updates.md §11).
/// </summary>
public readonly record struct FirmwareVersion(int Major, int Minor, int Patch) : IComparable<FirmwareVersion>
{
    public static bool TryParse(string? text, out FirmwareVersion version)
    {
        version = default;
        var parts = text?.Split('.');
        if (parts is not { Length: 3 }
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
        {
            return false;
        }

        version = new FirmwareVersion(major, minor, patch);
        return true;
    }

    public int CompareTo(FirmwareVersion other) =>
        Major != other.Major ? Major.CompareTo(other.Major)
        : Minor != other.Minor ? Minor.CompareTo(other.Minor)
        : Patch.CompareTo(other.Patch);

    public static bool operator >(FirmwareVersion left, FirmwareVersion right) => left.CompareTo(right) > 0;

    public static bool operator <(FirmwareVersion left, FirmwareVersion right) => left.CompareTo(right) < 0;

    public static bool operator >=(FirmwareVersion left, FirmwareVersion right) => left.CompareTo(right) >= 0;

    public static bool operator <=(FirmwareVersion left, FirmwareVersion right) => left.CompareTo(right) <= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

/// <summary>One downloadable file of a release, addressed through the REST API (a private repository refuses the browser URL).</summary>
public sealed record ReleaseAsset(string Name, string ApiUrl);

/// <summary>A GitHub release as the API lists it, before anything about Auris Pod is read into it.</summary>
public sealed record GitHubRelease(string Tag, bool Draft, string PageUrl, IReadOnlyList<ReleaseAsset> Assets);

/// <summary>
/// A Pod firmware release that can be installed: its tag (<c>pod-v0.6.0-dev-beta.2</c>), the version the Pod will then
/// report, the image and the checksums it is verified against (tools/release/build-pod-release.ps1 names them).
/// </summary>
public sealed record PodRelease(string Tag, FirmwareVersion Version, int Beta, bool IsDev, string PageUrl, ReleaseAsset Image, ReleaseAsset Sums)
{
    private static readonly Regex TagPattern = new(@"^pod-v(?<version>\d+\.\d+\.\d+)(?<dev>-dev)?-beta\.(?<beta>\d+)$", RegexOptions.CultureInvariant);

    public const string SumsAssetName = "SHA256SUMS.txt";

    /// <summary>
    /// Which releases this Nexus offers: a Dev-Release Nexus the Dev-Release firmware, a normal one the normal firmware,
    /// so the developer tools on each side match (docs/nexus/11-updates.md §11).
    /// </summary>
#if AURIS_DEV_TOOLS
    public const bool DevChannel = true;
#else
    public const bool DevChannel = false;
#endif

    /// <summary>
    /// The newest release of one channel: highest version, then highest beta of it. Drafts, other tags and a release
    /// missing its image or its checksums are not candidates — the last would be offered and then fail to verify.
    /// Pre-releases count: every release is one today.
    /// </summary>
    public static PodRelease? Latest(IEnumerable<GitHubRelease> releases, bool devChannel) =>
        releases
            .Where(r => !r.Draft)
            .Select(TryRead)
            .OfType<PodRelease>()
            .Where(r => r.IsDev == devChannel)
            .OrderByDescending(r => r.Version)
            .ThenByDescending(r => r.Beta)
            .FirstOrDefault();

    /// <summary>
    /// The first firmware with the A/B layout (docs/pod/10-firmware-update.md §10.4): the oldest a Pod can be created with, since creating one
    /// writes that layout directly (docs/root/05-interoperability.md §5.8).
    /// </summary>
    public static readonly FirmwareVersion OldestCreatable = new(0, 6, 0);

    /// <summary>
    /// Every version of one channel a Pod can be created with, newest first, each as its highest beta — the Pod reports
    /// only x.y.z, so two betas of one version are one choice to the user. The same exclusions as <see cref="Latest"/>.
    /// </summary>
    public static IReadOnlyList<PodRelease> Creatable(IEnumerable<GitHubRelease> releases, bool devChannel) =>
        [.. releases
            .Where(r => !r.Draft)
            .Select(TryRead)
            .OfType<PodRelease>()
            .Where(r => r.IsDev == devChannel && r.Version >= OldestCreatable)
            .GroupBy(r => r.Version)
            .Select(g => g.MaxBy(r => r.Beta)!) // a group is never empty
            .OrderByDescending(r => r.Version)];

    public static PodRelease? TryRead(GitHubRelease release)
    {
        var match = TagPattern.Match(release.Tag);
        if (!match.Success || !FirmwareVersion.TryParse(match.Groups["version"].Value, out var version))
        {
            return null;
        }

        var label = release.Tag["pod-v".Length..];
        var image = release.Assets.FirstOrDefault(a => a.Name.Equals($"Auris.Pod-{label}.uf2", StringComparison.OrdinalIgnoreCase));
        var sums = release.Assets.FirstOrDefault(a => a.Name.Equals(SumsAssetName, StringComparison.OrdinalIgnoreCase));
        if (image is null || sums is null)
        {
            return null;
        }

        var beta = int.Parse(match.Groups["beta"].Value, CultureInfo.InvariantCulture);
        return new PodRelease(release.Tag, version, beta, match.Groups["dev"].Success, release.PageUrl, image, sums);
    }
}
