using System.Text.RegularExpressions;
using Auris.Nexus.Firmware;

namespace Auris.Nexus.Updates;

/// <summary>
/// A release of the Auris PC software (Service + Nexus + Setup, one version — docs/setup/02-versioning.md §2, docs/setup/03-release-layout.md §3) that
/// this installation can update to: its tag (<c>v1.0.0</c>, or a beta's <c>v1.1.0-beta.1</c>), its version, the installer of the variant this
/// installation was made with, and the checksums the installer is verified against.
/// </summary>
public sealed record AppRelease(string Tag, SemanticVersion Version, string PageUrl, ReleaseAsset Installer, ReleaseAsset Sums)
{
    public const string FullVariant = "full";
    public const string LightVariant = "light";

    private static readonly Regex TagPattern = new(@"^v(?<version>\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The newest release whose installer exists for <paramref name="variant"/> on this channel: a Dev-Release Nexus
    /// takes the <c>-dev</c> installers, a normal one the unmarked ones (docs/setup/02-versioning.md §2).
    /// Drafts, other tags (<c>pod-v…</c>, <c>packages</c>, <c>languages</c>) and a release missing that installer or its
    /// checksums are not candidates.
    /// </summary>
    public static AppRelease? Latest(IEnumerable<GitHubRelease> releases, string variant, bool devChannel) =>
        releases
            .Where(r => !r.Draft)
            .Select(r => TryRead(r, variant, devChannel))
            .OfType<AppRelease>()
            .OrderByDescending(r => r.Version)
            .FirstOrDefault();

    public static AppRelease? TryRead(GitHubRelease release, string variant, bool devChannel)
    {
        var match = TagPattern.Match(release.Tag);
        if (!match.Success || !SemanticVersion.TryParse(match.Groups["version"].Value, out var version))
        {
            return null;
        }

        var name = InstallerName(version.ToString(), variant, devChannel);
        var installer = release.Assets.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var sums = release.Assets.FirstOrDefault(a => a.Name.Equals(PodRelease.SumsAssetName, StringComparison.OrdinalIgnoreCase));
        return installer is null || sums is null ? null : new AppRelease(release.Tag, version, release.PageUrl, installer, sums);
    }

    /// <summary>The installer's file name as tools/release/build-release.ps1 writes it.</summary>
    public static string InstallerName(string version, string variant, bool devChannel) =>
        $"Auris-Setup-{(variant == LightVariant ? "Light-" : "")}{version}{(devChannel ? "-dev" : "")}.exe";
}
