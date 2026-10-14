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
                // A snapped size's step (round(3.6rem, 2px)) is the grid it lands on, not a size.
                foreach (Match px in Pixels().Matches(SnapStep().Replace(declaration.Groups["value"].Value, ")")))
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

    /// <summary>
    /// Every size but a font size is snapped to the pixel grid, so the grid holds at any root the UI size setting
    /// picks (docs/nexus/08-theming.md §8.10): <c>round(Nrem, 2px)</c> when N is an even pixel count at the 10px root,
    /// <c>round(Nrem, 1px)</c> when odd. At 10px both are exactly N; at any other root an even size stays even, so
    /// a glyph stays centred in its circle.
    /// </summary>
    [Fact]
    public void EveryStylesheetSize_IsSnappedToItsGrid()
    {
        var found = new List<string>();
        foreach (var file in NexusSource.Files(".css"))
        {
            var css = CssComment().Replace(File.ReadAllText(file), string.Empty);
            foreach (Match declaration in Declaration().Matches(css))
            {
                var property = declaration.Groups["property"].Value;
                if (property is "font-size" || property.StartsWith("--text-", StringComparison.Ordinal))
                {
                    continue;
                }

                var value = declaration.Groups["value"].Value;
                foreach (Match snapped in SnappedRem().Matches(value))
                {
                    var pixels = (int)Math.Round(Math.Abs(double.Parse(snapped.Groups["n"].Value, CultureInfo.InvariantCulture)) * 10);
                    if (snapped.Groups["step"].Value != (pixels % 2 == 0 ? "2" : "1"))
                    {
                        found.Add($"{NexusSource.Relative(file)}: {property}: {snapped.Value} (wrong step)");
                    }
                }

                foreach (Match rem in Rem().Matches(SnappedRem().Replace(value, string.Empty)))
                {
                    if (double.Parse(rem.Groups["n"].Value, CultureInfo.InvariantCulture) != 0)
                    {
                        found.Add($"{NexusSource.Relative(file)}: {property}: {rem.Value} (not snapped)");
                    }
                }
            }
        }

        Assert.True(found.Count == 0, "Sizes off the pixel grid (round(Nrem, 2px) for an even pixel count, 1px for odd):\n" + string.Join("\n", found.Distinct()));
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

    /// <summary>
    /// A labelled control's text is its own <c>.label</c> element, never bare text: only the label is trimmed to its
    /// capitals and baseline, which is what centres it in the control (docs/nexus/08-theming.md §8.10). A bare label
    /// falls back to the font's own line box and reads low again.
    /// </summary>
    [Fact]
    public void EveryLabelledControl_WrapsItsText()
    {
        var found = new List<string>();
        foreach (var file in NexusSource.Files(".razor"))
        {
            var source = RazorComment().Replace(File.ReadAllText(file), string.Empty);
            foreach (Match start in ControlStart().Matches(source))
            {
                var tag = start.Groups["tag"].Value;
                var open = StartTagEnd(source, start.Index + start.Length);
                if (open < 0 || source[open - 1] == '/')
                {
                    continue;
                }

                var startTag = source[start.Index..(open + 1)];
                if (!ControlClass().IsMatch(startTag) || startTag.Contains("icon-only", StringComparison.Ordinal)
                    || startTag.Contains("seg-icon", StringComparison.Ordinal))
                {
                    continue;
                }

                var close = CloseOf(source, tag, open + 1);
                if (close < 0)
                {
                    continue;
                }

                // What is left once every child element, with its content, is taken out.
                var rest = source[(open + 1)..close];
                string previous;
                do
                {
                    previous = rest;
                    rest = InnermostElement().Replace(rest, string.Empty);
                }
                while (rest != previous);

                // A Razor block around a child element (a note's optional Retry button) is not text.
                rest = RazorBlockScaffold().Replace(rest, string.Empty);
                if (rest.Trim().Length > 0)
                {
                    found.Add($"{NexusSource.Relative(file)}: {startTag.Split('\n')[0].Trim()} … {rest.Trim()}");
                }
            }
        }

        Assert.True(found.Count == 0, "Labelled controls with bare text (wrap it in <span class=\"label\">):\n" + string.Join("\n", found));
    }

    /// <summary>The start tag's closing '>': the first one outside parentheses that is not a lambda's arrow.</summary>
    private static int StartTagEnd(string source, int from)
    {
        var depth = 0;
        for (var i = from; i < source.Length; i++)
        {
            switch (source[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                case '>' when depth <= 0 && source[i - 1] != '=':
                    return i;
            }
        }

        return -1;
    }

    /// <summary>Where the element opened before <paramref name="from"/> closes, counting nested elements of its name.</summary>
    private static int CloseOf(string source, string tag, int from)
    {
        var level = 1;
        foreach (Match t in new Regex($@"<(/?){tag}\b[^>]*?(/?)>").Matches(source, from))
        {
            level += t.Groups[1].Value == "/" ? -1 : t.Groups[2].Value == "/" ? 0 : 1;
            if (level == 0)
            {
                return t.Index;
            }
        }

        return -1;
    }

    [GeneratedRegex(@"<(?<tag>button|a|span|div)\b")]
    private static partial Regex ControlStart();

    [GeneratedRegex("""\bclass="(?:btn|pill|chip|seg-btn|link-chip|inline-note)(?=[\s"])""")]
    private static partial Regex ControlClass();

    /// <summary>The control-flow lines of a Razor block: <c>@if (…)</c>, <c>else</c>, and its braces.</summary>
    [GeneratedRegex(@"@(?:if|foreach|for|switch)\b[^\r\n]*|\belse\b[^\r\n{]*|[{}]")]
    private static partial Regex RazorBlockScaffold();

    /// <summary>A self-closing element, or one with no element inside it.</summary>
    [GeneratedRegex(@"<(\w+)\b[^<>]*/>|<(\w+)\b[^<>]*>[^<]*</\2>", RegexOptions.Singleline)]
    private static partial Regex InnermostElement();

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

    [GeneratedRegex(@"round\((?<n>-?\d*\.?\d+)rem,\s*(?<step>[12])px\)")]
    private static partial Regex SnappedRem();

    [GeneratedRegex(@",\s*[12]px\)")]
    private static partial Regex SnapStep();

    [GeneratedRegex(@"(?<![\w.])(?<n>\d*\.?\d+)rem\b")]
    private static partial Regex Rem();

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
