using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class DevDetail
{
    [Parameter] public string? Text { get; set; }

    private string? Shown => Only(Text);

    /// <summary>
    /// <paramref name="text"/> in a developer build, null in a normal release — for a detail that cannot be a note of
    /// its own (a tooltip, a notification's detail line). A null attribute is left out of the markup altogether.
    /// </summary>
#if AURIS_DEV_TOOLS
    public static string? Only(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
#else
    public static string? Only(string? text) => null;
#endif
}
