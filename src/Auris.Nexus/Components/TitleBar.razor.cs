using Auris.Nexus.Client;
using Auris.Nexus.Components.Settings;
using Auris.Nexus.Pages;
using Auris.Nexus.Resources;
using Auris.Nexus.Settings;
using Auris.Nexus.Startup;
using Auris.Nexus.State;
using Auris.Nexus.Theming;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;

namespace Auris.Nexus.Components;

public partial class TitleBar
{
    private bool _maximized;

    /// <summary>The breadcrumb a detail page puts here instead of the app name (docs/nexus/05-screens.md §5.3, §5.6).</summary>
    [Parameter] public string? Title { get; set; }

    /// <summary>Set on a detail page: turns the Auris mark into a back control, as the mockups have it.</summary>
    [Parameter] public string? BackHref { get; set; }

    [Parameter] public bool DevTools { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }

    protected override void OnInitialized()
    {
        _maximized = Window.IsMaximized;
        Subscribe(h => Window.StateChanged += h, h => Window.StateChanged -= h);
    }

    protected override void OnParametersSet()
    {
        // Re-read on every render the StateChanged subscription triggers: a Snap or a Win+↑ maximises without the button.
        _maximized = Window.IsMaximized;
    }

    private void ToggleMaximize()
    {
        Window.ToggleMaximize();
        _maximized = Window.IsMaximized;
    }

    private void BeginDrag(PointerEventArgs e)
    {
        // Left button only, and not the second press of a double-click — that one maximises instead.
        if (e.Button == 0 && e.Detail < 2)
        {
            Window.BeginDrag();
        }
    }
}
