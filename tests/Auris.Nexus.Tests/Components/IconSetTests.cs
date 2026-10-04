using System.Xml.Linq;
using Auris.Nexus.Components.Icons;

namespace Auris.Nexus.Tests.Components;

/// <summary>
/// Every icon set must draw every name (docs/nexus/08-theming.md §8.8) — a missing one would otherwise only show up as a crash on whichever
/// page first asks for it. New sets are added to <see cref="Sets"/>.
/// </summary>
public class IconSetTests
{
    public static TheoryData<IIconSet> Sets => new() { new FluentIconSet() };

    public static TheoryData<IconName> Names => new(Enum.GetValues<IconName>());

    [Theory]
    [MemberData(nameof(Sets))]
    public void SetSuppliesEveryName(IIconSet set)
    {
        var missing = Enum.GetValues<IconName>().Where(name => !Supplies(set, name)).ToList();
        Assert.True(missing.Count == 0, $"{set.GetType().Name} has no glyph for: {string.Join(", ", missing)}");
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void EveryGlyphIsWellFormedSvg(IconName name)
    {
        var glyph = new FluentIconSet().Get(name);

        // Parses as SVG content, and paints only in the icon's own colour: a hard-coded fill or stroke would break
        // the currentColor rule that keeps status colours in tokens.css.
        var root = XElement.Parse($"<svg xmlns=\"http://www.w3.org/2000/svg\">{glyph.Markup}</svg>");
        var painted = root.Descendants().SelectMany(e => e.Attributes())
            .Where(a => a.Name.LocalName is "fill" or "stroke" && a.Value is not ("none" or "currentColor"));
        Assert.Empty(painted);
        Assert.Matches(@"^0 0 (20|24) (20|24)$", glyph.ViewBox);
        if (glyph.Paint == IconPaint.Stroke)
        {
            Assert.True(glyph.StrokeWidth > 0);
        }
    }

    private static bool Supplies(IIconSet set, IconName name)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(set.Get(name).Markup);
        }
        catch (KeyNotFoundException)
        {
            return false;
        }
    }
}
