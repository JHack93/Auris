using System.Text.RegularExpressions;
using Auris.Nexus.Tests.Infrastructure;

namespace Auris.Nexus.Tests.Theming;

/// <summary>
/// docs/nexus/08-theming.md §8.3 (backlog F1): every colour in the two theme blocks — backgrounds, surfaces, borders, text, shadows — is a
/// pure neutral grey. Colour belongs to the semantic set in the theme-invariant block, and a tinted grey creeping back
/// in is exactly how the UI came to read blue before.
/// </summary>
public partial class PaletteTests
{
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void ThemeBlocks_UseOnlyNeutralGreys(string theme)
    {
        var css = File.ReadAllText(Path.Combine(NexusSource.Root, "wwwroot", "css", "tokens.css"));
        var block = Regex.Match(css, $@":root\[data-theme=""{theme}""\]\s*\{{(?<body>[^}}]*)\}}").Groups["body"].Value;
        Assert.NotEmpty(block);

        var tinted = new List<string>();
        foreach (Match hex in Hex().Matches(block))
        {
            var v = hex.Groups["v"].Value;
            if (!(v[0..2] == v[2..4] && v[2..4] == v[4..6]))
            {
                tinted.Add(hex.Value);
            }
        }

        foreach (Match rgb in Rgb().Matches(block))
        {
            if (!(rgb.Groups["r"].Value == rgb.Groups["g"].Value && rgb.Groups["g"].Value == rgb.Groups["b"].Value))
            {
                tinted.Add(rgb.Value);
            }
        }

        Assert.True(tinted.Count == 0, $"{theme} theme has non-neutral colours: {string.Join(", ", tinted)}");
    }

    [GeneratedRegex("#(?<v>[0-9a-fA-F]{6})\\b")]
    private static partial Regex Hex();

    [GeneratedRegex(@"rgba?\(\s*(?<r>\d+)\s*,\s*(?<g>\d+)\s*,\s*(?<b>\d+)")]
    private static partial Regex Rgb();
}
