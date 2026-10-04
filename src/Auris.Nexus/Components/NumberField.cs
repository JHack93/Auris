using System.Globalization;

namespace Auris.Nexus.Components;

/// <summary>
/// How wide a number field is drawn (backlog D6): wide enough for the longest value its range allows, so "30000" is
/// never clipped and "5" does not sit in a box made for six digits. Returned as a <c>num-N</c> class (N characters,
/// app.css) rather than an inline width, per docs/nexus/08-theming.md §8.10.
/// </summary>
public static class NumberField
{
    // Room for a decimal such as "1.75" even when the range is 1–10, and a cap the widest real range fits under.
    private const int MinChars = 4;
    private const int MaxChars = 8;

    public static string WidthClass(double? min, double? max)
    {
        var chars = Math.Max(Length(min), Length(max));
        return "num-" + Math.Clamp(chars, MinChars, MaxChars).ToString(CultureInfo.InvariantCulture);
    }

    private static int Length(double? value) =>
        value is { } v ? v.ToString(CultureInfo.InvariantCulture).Length : 0;
}
