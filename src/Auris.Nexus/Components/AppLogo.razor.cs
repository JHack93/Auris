using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class AppLogo
{
    /// <summary>The logo's size in CSS pixels at the base root font size, rendered in rem — as <see cref="Icon.Size"/>.</summary>
    [Parameter] public int Size { get; set; } = 16;

    // One per instance: two logos on a page (titlebar and Info) must not share a gradient id, or one of them paints
    // from a gradient that belongs to the other and vanishes with it.
    private readonly string _waveId = "auris-wave-" + Guid.NewGuid().ToString("N");

    private string SizeRem => (Size / 16.0).ToString("0.####", CultureInfo.InvariantCulture) + "rem";
}
