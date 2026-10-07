using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class DevDetail
{
    [Parameter] public string? Text { get; set; }

#if AURIS_DEV_TOOLS
    private string? Shown => string.IsNullOrWhiteSpace(Text) ? null : Text;
#else
    private string? Shown => null;
#endif
}
