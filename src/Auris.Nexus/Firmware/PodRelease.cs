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
/// A Pod firmware release that can be installed: its tag (<c>pod-v1.1.0</c>, or a beta's <c>pod-v1.2.0-beta.2</c>), the
/// version the Pod will then report, the image of one variant and the checksums it is verified against
/// (tools/release/build-pod-release.ps1 names them). <see cref="Beta"/> is null for a final release. A release may carry
/// both variants under one tag, told apart by the image's name (<c>Auris.Pod-1.1.0.uf2</c>, <c>Auris.Pod-1.1.0-dev.uf2</c>,
/// <c>Auris.Pod-0.7.0-dev-beta.2.uf2</c>); releases up to 0.6.0 had the Dev-Release alone under a <c>-dev</c> tag, and
/// are read the same way, by their image.
/// </summary>
public sealed record PodRelease(string Tag, FirmwareVersion Version, int? Beta, string PageUrl, ReleaseAsset Image, ReleaseAsset Sums)
{
    private static readonly Regex TagPattern = new(@"^pod-v(?<version>\d+\.\d+\.\d+)(?:(?:-dev)?-beta\.(?<beta>\d+))?$", RegexOptions.CultureInvariant);

    /// <summary>Orders the builds of one version: its betas by number, then the final release above all of them.</summary>
    private int BuildRank => Beta ?? int.MaxValue;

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
    /// The newest release of one channel: highest version, then its final release, else its highest beta. Drafts, other
    /// tags and a release missing that channel's image or its checksums are not candidates — the last would be offered
    /// and then fail to verify. Pre-releases (betas) count like any other release.
    /// </summary>
    public static PodRelease? Latest(IEnumerable<GitHubRelease> releases, bool devChannel) =>
        releases
            .Where(r => !r.Draft)
            .Select(r => TryRead(r, devChannel))
            .OfType<PodRelease>()
            .OrderByDescending(r => r.Version)
            .ThenByDescending(r => r.BuildRank)
            .FirstOrDefault();

    /// <summary>
    /// The first firmware with the A/B layout (docs/pod/10-firmware-update.md §10.4): the oldest a Pod can be created with, since creating one
    /// writes that layout directly (docs/root/05-interoperability.md §5.8).
    /// </summary>
    public static readonly FirmwareVersion OldestCreatable = new(0, 6, 0);

    /// <summary>
    /// Every version of one channel a Pod can be created with, newest first, each as its newest build (final, else highest
    /// beta) — the Pod reports only x.y.z, so two builds of one version are one choice to the user. The same exclusions as <see cref="Latest"/>.
    /// </summary>
    public static IReadOnlyList<PodRelease> Creatable(IEnumerable<GitHubRelease> releases, bool devChannel) =>
        [.. releases
            .Where(r => !r.Draft)
            .Select(r => TryRead(r, devChannel))
            .OfType<PodRelease>()
            .Where(r => r.Version >= OldestCreatable)
            .GroupBy(r => r.Version)
            .Select(g => g.MaxBy(r => r.BuildRank)!) // a group is never empty
            .OrderByDescending(r => r.Version)];

    /// <summary>The release as <paramref name="devChannel"/> sees it, or null when it holds no image of that variant.</summary>
    public static PodRelease? TryRead(GitHubRelease release, bool devChannel)
    {
        var match = TagPattern.Match(release.Tag);
        if (!match.Success || !FirmwareVersion.TryParse(match.Groups["version"].Value, out var version))
        {
            return null;
        }

        int? beta = match.Groups["beta"].Success ? int.Parse(match.Groups["beta"].Value, CultureInfo.InvariantCulture) : null;
        var name = ImageName(version, beta, devChannel);
        var image = release.Assets.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var sums = release.Assets.FirstOrDefault(a => a.Name.Equals(SumsAssetName, StringComparison.OrdinalIgnoreCase));
        if (image is null || sums is null)
        {
            return null;
        }

        return new PodRelease(release.Tag, version, beta, release.PageUrl, image, sums);
    }

    /// <summary>The image's file name as tools/release/build-pod-release.ps1 writes it.</summary>
    public static string ImageName(FirmwareVersion version, int? beta, bool devChannel) =>
        $"Auris.Pod-{version}{(devChannel ? "-dev" : "")}{(beta is { } n ? $"-beta.{n}" : "")}.uf2";
}
