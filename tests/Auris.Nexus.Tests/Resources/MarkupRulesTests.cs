using System.Globalization;
using System.Text.RegularExpressions;
using Auris.Nexus.Tests.Infrastructure;

namespace Auris.Nexus.Tests.Resources;

/// <summary>
/// docs/nexus/08-theming.md §8.10's component and CSS rules, checked on the source the way <see cref="UiTextTests"/>
/// checks the keyed-strings rule: a rule nobody enforces drifts, and these three drifted all the way to 77 inline
/// styles and ~340 pixel sizes before they were written down (backlog A2).
/// </summary>
public partial class MarkupRulesTests
{
    /// <summary>
    /// No inline style anywhere, not even for a value set at runtime: a size the user drags (the trace panel) is set
    /// by script as a custom property the stylesheet reads, never written into markup.
    /// </summary>
    [Fact]
    public void NoRazorFile_HasAnInlineStyleOrAStyleBlock()
    {
        var found = NexusSource.Files(".razor")
            .SelectMany(file => InlineStyle().Matches(File.ReadAllText(file))
                .Select(m => $"{NexusSource.Relative(file)}: {m.Value.Trim()}"))
            .Concat(NexusSource.Files(".razor")
                .Where(file => File.ReadAllText(file).Contains("<style", StringComparison.OrdinalIgnoreCase))
                .Select(file => $"{NexusSource.Relative(file)}: <style> block"))
            .ToList();

        Assert.True(found.Count == 0, "Inline styles (use a class — app.css if shared, the component's .razor.css if not):\n"
            + string.Join("\n", found));
    }

    [Fact]
    public void NoRazorFile_HasACodeBlock()
    {
        var found = NexusSource.Files(".razor")
            .Where(file => CodeBlock().IsMatch(File.ReadAllText(file)))
            .Select(NexusSource.Relative)
            .ToList();

        Assert.True(found.Count == 0, "@code blocks (move the logic to the .razor.cs partial class):\n" + string.Join("\n", found));
    }

    /// <summary>
    /// A state attribute is the string "true" or "false", never a bare bool: Blazor drops an attribute bound to false,
    /// so an off switch or an unselected tab reached assistive technology with no state at all (found 2026-10-07).
    /// </summary>
    [Fact]
    public void NoAriaState_IsBoundToABareBool()
    {
        var found = NexusSource.Files(".razor")
            .SelectMany(file => AriaState().Matches(File.ReadAllText(file))
                .Where(m => !m.Groups["value"].Value.Contains("\"true\"", StringComparison.Ordinal))
                .Select(m => $"{NexusSource.Relative(file)}: {m.Value}"))
            .ToList();

        Assert.True(found.Count == 0, "ARIA states bound to a bool (write @(x ? \"true\" : \"false\")):\n" + string.Join("\n", found));
    }

    /// <summary>
    /// rem for every size, so the root font size scales the whole UI; px only for hairlines — at most 2.5px, and only
    /// on the properties hairlines are drawn with (borders, outlines, shadows, a 1px divider's own height or width).
    /// Comments are ignored: prose may mention pixels.
    /// </summary>
    [Fact]
    public void NoStylesheet_UsesPixelsBeyondHairlines()
    {
        var found = new List<string>();
        foreach (var file in NexusSource.Files(".css"))
        {
            var css = CssComment().Replace(File.ReadAllText(file), string.Empty);
            foreach (Match declaration in Declaration().Matches(css))
            {
                var property = declaration.Groups["property"].Value;
                foreach (Match px in Pixels().Matches(declaration.Groups["value"].Value))
                {
                    var size = double.Parse(px.Groups["n"].Value, CultureInfo.InvariantCulture);
                    if (size > 2.5 || !HairlineProperty().IsMatch(property))
                    {
                        found.Add($"{NexusSource.Relative(file)}: {property}: {declaration.Groups["value"].Value.Trim()}");
                    }
                }
            }
        }

        Assert.True(found.Count == 0, "Pixel sizes outside hairlines (use rem: the root is 10px, so .1rem = 1px):\n" + string.Join("\n", found.Distinct()));
    }

    /// <summary>
    /// At most one decimal in a rem value: at the 10px root that is a whole pixel, so every size lands on the pixel
    /// grid. Values converted from another root (.21875rem) are what made glyphs hard to centre.
    /// </summary>
    [Fact]
    public void NoStylesheet_UsesRemWithMoreThanOneDecimal()
    {
        var found = NexusSource.Files(".css")
            .SelectMany(file => FineRem().Matches(CssComment().Replace(File.ReadAllText(file), string.Empty))
                .Select(m => $"{NexusSource.Relative(file)}: {m.Value}"))
            .ToList();

        Assert.True(found.Count == 0, "rem values with more than one decimal:\n" + string.Join("\n", found));
    }

    [Fact]
    public void NoMarkup_SizesAnythingInPixels()
    {
        var found = NexusSource.Files(".razor")
            .SelectMany(file => MarkupPixels().Matches(RazorComment().Replace(File.ReadAllText(file), string.Empty))
                .Select(m => $"{NexusSource.Relative(file)}: {m.Value.Trim()}"))
            .ToList();

        Assert.True(found.Count == 0, "Pixel sizes in markup:\n" + string.Join("\n", found));
    }

    /// <summary>
    /// No size in markup at all: no width or height attribute (an SVG's included), no Size parameter on a component.
    /// Every size is in a stylesheet, beside the element it belongs to.
    /// </summary>
    [Fact]
    public void NoMarkup_SizesAnythingAtAll()
    {
        var found = NexusSource.Files(".razor")
            .SelectMany(file => MarkupSize().Matches(RazorComment().Replace(File.ReadAllText(file), string.Empty))
                .Select(m => $"{NexusSource.Relative(file)}: {m.Value.Trim()}"))
            .ToList();

        Assert.True(found.Count == 0, "Sizes in markup (size it in CSS):\n" + string.Join("\n", found));
    }

    /// <summary>Every icon is drawn at one of the sizes of docs/nexus/08-theming.md §8.8, by its size class.</summary>
    [Fact]
    public void EveryIcon_HasASizeClass()
    {
        var found = NexusSource.Files(".razor")
            .SelectMany(file => IconTag().Matches(RazorComment().Replace(File.ReadAllText(file), string.Empty))
                .Where(m => !IconSizeClass().IsMatch(m.Value))
                .Select(m => $"{NexusSource.Relative(file)}: {m.Value}"))
            .ToList();

        Assert.True(found.Count == 0, "Icons without a size class (icon-xs …, app.css):\n" + string.Join("\n", found));
    }

    [GeneratedRegex("""\sstyle\s*=\s*"[^"]*(?:"[^"]*")*?[^"]*"(?=[\s/>@])""")]
    private static partial Regex InlineStyle();

    [GeneratedRegex(@"^\s*@(code|functions)\b", RegexOptions.Multiline)]
    private static partial Regex CodeBlock();

    /// <summary>An ARIA state bound to an expression; the value runs to the attribute's closing quote.</summary>
    [GeneratedRegex("""aria-(?:checked|selected|pressed|expanded)="(?<value>@[^"]*(?:"[^"]*"[^"]*)*?)"(?=[\s/>])""")]
    private static partial Regex AriaState();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex CssComment();

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex RazorComment();

    [GeneratedRegex(@"(?<![\w.])\d*\.\d{2,}rem\b")]
    private static partial Regex FineRem();

    /// <summary>A width or height attribute on any element, or a Size parameter on any component.</summary>
    [GeneratedRegex("""\s(?:width|height|Size)\s*=\s*"[^"]*"(?=[\s/>])""")]
    private static partial Regex MarkupSize();

    [GeneratedRegex(@"<Icon\b[^>]*?/>", RegexOptions.Singleline)]
    private static partial Regex IconTag();

    [GeneratedRegex(@"\bicon-[\w-]+")]
    private static partial Regex IconSizeClass();

    [GeneratedRegex(@"(?<property>--?[\w-]+|[a-z][\w-]*)\s*:\s*(?<value>[^;{}]*)")]
    private static partial Regex Declaration();

    [GeneratedRegex(@"(?<![\w.#-])-?(?<n>\d*\.?\d+)px\b")]
    private static partial Regex Pixels();

    [GeneratedRegex(@"^(border|outline|box-shadow|--shadow|--hairline|height|width|min-height|min-width)")]
    private static partial Regex HairlineProperty();

    /// <summary>A pixel length in an attribute value, or a bare number in an SVG's width or height.</summary>
    [GeneratedRegex("""\d+(?:\.\d+)?px\b|\s(?:width|height)="\d+(?:\.\d+)?(?=")""")]
    private static partial Regex MarkupPixels();
}
