using System.Globalization;
using Auris.Nexus.Components.Icons;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class Icon
{
    [Inject] private IIconSet Icons { get; set; } = default!;

    [Parameter, EditorRequired] public IconName Name { get; set; }

    /// <summary>Extra classes for the <c>&lt;svg&gt;</c>, its size class among them (docs/nexus/08-theming.md §8.8).</summary>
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

    private bool Stroked => _glyph.Paint == IconPaint.Stroke;

    // Null leaves the attribute out, so a filled glyph carries no stroke attributes at all.
    private string FillValue => Stroked ? "none" : "currentColor";

    private string? StrokeValue => Stroked ? "currentColor" : null;

    private string? StrokeWidthValue => Stroked ? _glyph.StrokeWidth.ToString(CultureInfo.InvariantCulture) : null;

    private string? LineCap => Stroked ? "round" : null;

    private string CssClass => string.Join(' ', new[] { "icon", Class, _glyph.Spins ? "spinner" : null }.Where(c => !string.IsNullOrWhiteSpace(c)));
}
