#if AURIS_DEV_TOOLS
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Dev;

public partial class PodSetupBuildChoice
{
    /// <summary>Dev-Release firmware is chosen; otherwise the normal build.</summary>
    [Parameter] public bool DevBuild { get; set; }

    [Parameter] public EventCallback<bool> OnChanged { get; set; }

    private Task ChooseAsync(bool devBuild) => devBuild == DevBuild ? Task.CompletedTask : OnChanged.InvokeAsync(devBuild);
}
#endif
