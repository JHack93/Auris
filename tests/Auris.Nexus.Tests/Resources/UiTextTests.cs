using System.Resources;
using System.Text.RegularExpressions;
using Auris.Contracts.Pipe;
using Auris.Nexus.Hosting;
using Auris.Nexus.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace Auris.Nexus.Tests.Resources;

/// <summary>
/// The UI's strings, checked the way the app actually reaches them. Two failures these guard against were both
/// silent on screen — a missing string renders as its own key, not as an error:
/// the localizer looking for the wrong resource name (every string on screen was its key until 2026-09-22), and a
/// key used in markup that the resx never gained.
/// </summary>
public partial class UiTextTests
{
    [Fact]
    public void TheLocalizerTheUiIsGiven_FindsTheResourceFile()
    {
        using var services = new ServiceCollection().AddLogging().AddNexusUi().BuildServiceProvider();
        var localizer = services.GetRequiredService<IStringLocalizer<UiText>>();

        var name = localizer["App_Name"];

        Assert.False(name.ResourceNotFound, $"looked for resource '{name.SearchedLocation}'");
        Assert.Equal("Auris Nexus", name.Value);
    }

    [Fact]
    public void EveryKeyTheSourceNamesLiterally_ExistsInTheResx()
    {
        var known = ResxKeys();
        var missing = SourceFiles()
            .SelectMany(file => LiteralKey().Matches(File.ReadAllText(file))
                .Select(m => (Key: m.Groups["key"].Value, File: Path.GetFileName(file))))
            .Where(use => !known.Contains(use.Key))
            .Select(use => $"{use.Key} ({use.File})")
            .Distinct()
            .ToList();

        Assert.True(missing.Count == 0, "Keys used but not in UiText.resx: " + string.Join(", ", missing));
    }

    /// <summary>The category heading key is built from the enum, so no literal ever names it.</summary>
    [Fact]
    public void EverySettingCategory_HasAHeading()
    {
        var known = ResxKeys();
        var missing = Enum.GetNames<SettingCategory>().Where(c => !known.Contains("Settings_Category_" + c)).ToList();

        Assert.True(missing.Count == 0, "Categories with no heading: " + string.Join(", ", missing));
    }

    private static HashSet<string> ResxKeys()
    {
        using var reader = new ResXResourceReaderShim(Path.Combine(NexusSourceRoot(), "Resources", "UiText.resx"));
        return reader.Keys;
    }

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(NexusSourceRoot(), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static string NexusSourceRoot()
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

    /// <summary>
    /// A key handed straight to the localizer (<c>T["Key"]</c>, <c>T["Key", arg]</c>), or a status/nav label key
    /// carried in a record and looked up later.
    /// </summary>
    [GeneratedRegex("""(?:T\["|"(?=(?:PodStatus|AudioStatus|Nav)_))(?<key>[A-Za-z][A-Za-z0-9]*_[A-Za-z0-9_]+)"(?!\s*\+)""")]
    private static partial Regex LiteralKey();

    /// <summary>Reads just the data names out of a .resx — enough for a key check, with no WinForms dependency.</summary>
    private sealed class ResXResourceReaderShim(string path) : IDisposable
    {
        public HashSet<string> Keys { get; } =
            [.. System.Xml.Linq.XDocument.Load(path).Root!.Elements("data").Select(e => (string)e.Attribute("name")!)];

        public void Dispose()
        {
        }
    }
}
