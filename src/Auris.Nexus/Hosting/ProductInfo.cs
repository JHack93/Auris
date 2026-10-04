using System.Reflection;

namespace Auris.Nexus.Hosting;

/// <summary>
/// What the Info page says about this build and where it points (docs/nexus/05-screens.md §5.8). Written once here, so
/// "Copy info" and the page can never disagree, and a future change — the licence once it is chosen, the repository
/// once it is public — is one line.
/// </summary>
public static class ProductInfo
{
    public const string Repository = "https://github.com/JHack93/Auris";

    public const string Issues = Repository + "/issues";

    /// <summary>The Pod firmware keeps its own changelog; a firmware version alone does not name its GitHub release.</summary>
    public const string PodChangelog = Repository + "/blob/main/src/Auris.Pod/CHANGELOG.md";

    public const string Copyright = "© 2026 Giuseppe Gasparro and contributors";

    /// <summary>
    /// The licence Auris itself is released under, as its SPDX identifier. Not chosen yet (user, 2026-09-29): while it
    /// is null the page shows no licence row and the repository carries no LICENSE file.
    /// </summary>
    public static readonly string? License = null;

    /// <summary>
    /// The version every Auris PC component shares (Directory.Build.props), without the "+commit" suffix the SDK
    /// appends to the informational version.
    /// </summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>
    /// CHANGELOG.md on main, opened at this version's section through the explicit anchor above each heading, which
    /// tools/release requires before publishing. An unreleased version has no anchor, and GitHub then opens the file at
    /// the top, where its [Unreleased] section is. The file rather than the release page, which does not exist for an
    /// unpublished build and shows one version only.
    /// </summary>
    public static string Changelog => $"{Repository}/blob/main/CHANGELOG.md#v{Version}";

    /// <summary>The three builds of docs/service/18-release-variants.md §18.3, named as a user would see them.</summary>
    public static string BuildVariant =>
#if DEBUG
        "Debug";
#elif AURIS_DEV_TOOLS
        "Dev-Release";
#else
        "Release";
#endif

    private static string ReadVersion()
    {
        var informational = typeof(ProductInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return informational?.Split('+')[0] ?? "0.0.0";
    }
}
