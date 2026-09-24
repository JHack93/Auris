namespace Auris.Nexus.Tests.Infrastructure;

/// <summary>
/// Nexus's source tree, for the tests that check rules about the source itself (keyed strings, markup and CSS rules)
/// rather than behaviour. Found by walking up from the test output, so it works from any build configuration.
/// </summary>
internal static class NexusSource
{
    public static string Root { get; } = FindRoot();

    /// <summary>Every file under the source tree with one of <paramref name="extensions"/>, build output excluded.</summary>
    public static IEnumerable<string> Files(params string[] extensions) =>
        Directory.EnumerateFiles(Root, "*.*", SearchOption.AllDirectories)
            .Where(f => extensions.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    /// <summary>A path relative to the source root, with forward slashes, for messages and allow-lists.</summary>
    public static string Relative(string path) => Path.GetRelativePath(Root, path).Replace(Path.DirectorySeparatorChar, '/');

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Auris.Nexus");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("src/Auris.Nexus not found above the test output directory.");
    }
}
