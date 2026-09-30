using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Auris.Nexus.Components;

public partial class TabStrip
{
    [Inject] private IJSRuntime JS { get; set; } = default!;

    /// <summary>The tab buttons themselves.</summary>
    [Parameter, EditorRequired] public RenderFragment ChildContent { get; set; } = default!;

    private ElementReference _strip;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        try
        {
            // Once per strip element: the script watches its scroll position and size from then on (nexus.js).
            await JS.InvokeVoidAsync("aurisTabs.attach", _strip);
        }
        catch (JSDisconnectedException)
        {
            // The window closed while the page drew; nothing left to watch.
        }
    }
}
