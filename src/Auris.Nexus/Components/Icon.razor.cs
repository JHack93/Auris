using System.Globalization;
using Auris.Nexus.Components.Icons;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class Icon
{
    [Inject] private IIconSet Icons { get; set; } = default!;

    [Parameter, EditorRequired] public IconName Name { get; set; }

    /// <summary>
    /// The icon's size in CSS pixels at the base root font size (16px). It is rendered in rem (docs/nexus/08-theming.md §8.10), so an icon grows
    /// and shrinks with the text beside it when the root size changes; the number only reads as pixels because that
    /// is how every design reference states it.
    /// </summary>
    [Parameter] public int Size { get; set; } = 16;

    [Parameter] public string? Class { get; set; }

    // Unique per instance: the glyph's IdToken becomes this, so two copies of a masked glyph never share an id.
    private readonly string _id = "icon-" + Guid.NewGuid().ToString("N");

    private IconGlyph _glyph = default!;
    private string _markup = "";

    protected override void OnParametersSet()
    {
        _glyph = Icons.Get(Name);
        _markup = _glyph.Markup.Replace(IconGlyph.IdToken, _id, StringComparison.Ordinal);
    }

    private string SizeRem => (Size / 16.0).ToString("0.####", CultureInfo.InvariantCulture) + "rem";

    private bool Stroked => _glyph.Paint == IconPaint.Stroke;

    // Null leaves the attribute out, so a filled glyph carries no stroke attributes at all.
    private string FillValue => Stroked ? "none" : "currentColor";

    private string? StrokeValue => Stroked ? "currentColor" : null;

    private string? StrokeWidthValue => Stroked ? _glyph.StrokeWidth.ToString(CultureInfo.InvariantCulture) : null;

    private string? LineCap => Stroked ? "round" : null;

    private string? CssClass => _glyph.Spins ? string.Join(' ', new[] { Class, "spinner" }.Where(c => c is not null)) : Class;
}
