using System.Text;
using System.Text.RegularExpressions;

namespace Auris.Repo.Tests;

/// <summary>Root CLAUDE.md §7: rules about the repository's files that nothing else would catch.</summary>
public class RepoHygieneTests
{
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    // A developer's own machine, never the product: a user profile, a temp folder, a tool's install folder, or
    // anything installed on a drive other than C:. The product's own defaults (%ProgramFiles%\Auris,
    // C:\ProgramData\Auris) are not matched.
    private static readonly Regex MachinePath = new(
        @"[A-Za-z]:[\\/]+Users[\\/]" +
        @"|[\\/]AppData[\\/]+Local[\\/]+Temp[\\/]" +
        @"|[A-Za-z]:[\\/]+Program Files(?: \(x86\))?[\\/]+(?:Microsoft Visual Studio|RaspberryPi|xpack|ArmGnuToolchain|Inno Setup)" +
        @"|[A-Za-z]:[\\/]+Windows Kits" +
        @"|\b[D-Zd-z]:[\\/]+(?:Program Files|ProgramData|Users)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Fact]
    public void PowerShellScriptsCarryAUtf8Bom()
    {
        // Windows PowerShell 5.1 reads a BOM-less script as ANSI: every § and — is mangled, and a — inside a string
        // literal decodes to a curly quote that PowerShell parses as a real one.
        var missing = TrackedFiles.All
            .Where(path => path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
            .Where(path => !File.ReadAllBytes(Path.Combine(TrackedFiles.Root, path)).AsSpan().StartsWith(Utf8Bom))
            .ToList();

        Assert.True(missing.Count == 0, "Save as UTF-8 with BOM: " + string.Join(", ", missing));
    }

    [Fact]
    public void NoFileNamesAMachinesPaths()
    {
        var hits = new List<string>();
        foreach (var path in TrackedFiles.All)
        {
            var bytes = File.ReadAllBytes(Path.Combine(TrackedFiles.Root, path));
            if (Array.IndexOf(bytes, (byte)0) >= 0)
            {
                continue; // binary
            }

            var lines = Encoding.UTF8.GetString(bytes).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (MachinePath.IsMatch(lines[i]))
                {
                    hits.Add($"{path}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        Assert.True(hits.Count == 0,
            "Machine-specific paths belong in the developer's CLAUDE.local.md, not the repo:\n" + string.Join("\n", hits));
    }

    [Fact]
    public void EmbeddedResourcesAreTracked()
    {
        // A resource present only on the machine that made it builds there and nowhere else: *.bin once swallowed
        // Service's embedded partition table (docs/service/23-pod-firmware-update.md §23.8).
        var tracked = TrackedFiles.All.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        foreach (var project in TrackedFiles.All.Where(path => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)))
        {
            var projectDir = Path.GetDirectoryName(project)!; // a tracked file always has a directory, if only ""
            var xml = System.Xml.Linq.XDocument.Load(Path.Combine(TrackedFiles.Root, project));
            foreach (var item in xml.Descendants().Where(e => e.Name.LocalName == "EmbeddedResource"))
            {
                var include = (string?)item.Attribute("Include");
                if (include is null || include.Contains('*') || include.Contains('$'))
                {
                    continue; // globs and computed paths name no single file
                }

                var path = Path.Combine(projectDir, include).Replace('\\', '/');
                if (!tracked.Contains(path))
                {
                    missing.Add($"{project}: {include}");
                }
            }
        }

        Assert.True(missing.Count == 0, "Embedded resources not tracked by git (check .gitignore):\n" + string.Join("\n", missing));
    }
}
