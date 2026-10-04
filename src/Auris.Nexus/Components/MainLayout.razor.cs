using Auris.Nexus.Client;
using Auris.Nexus.Components.Settings;
using Auris.Nexus.Pages;
using Auris.Nexus.Resources;
using Auris.Nexus.Settings;
using Auris.Nexus.Startup;
using Auris.Nexus.State;
using Auris.Nexus.Theming;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;

namespace Auris.Nexus.Components;

public partial class MainLayout
{
    /// <summary>
    /// docs/nexus/07-release-variants.md §7.1's "absent, not runtime-hidden", as far as Razor allows it to be taken. The trace components' .razor
    /// files are excluded from a Release compilation by the csproj (see its <c>AurisDevTools</c> condition), so
    /// there is genuinely no such type in that binary — which is also why the layout cannot name the component in
    /// its markup. It renders a fragment instead, and the fragment is the thing the preprocessor swaps out: in a
    /// Release build the branch below returns an empty fragment and nothing anywhere references the type.
    /// </summary>
#if AURIS_DEV_TOOLS
    private static readonly bool DevToolsBuild = true;

    private static RenderFragment TracePanel(TraceDock position) => builder =>
    {
        builder.OpenComponent<Auris.Nexus.Components.Trace.TraceTerminalPanel>(0);
        builder.AddComponentParameter(1, nameof(Auris.Nexus.Components.Trace.TraceTerminalPanel.Position), position);
        builder.CloseComponent();
    };
#else
    private static readonly bool DevToolsBuild = false;

    private static RenderFragment TracePanel(TraceDock position) => _ => { };
#endif

    protected override void OnInitialized()
    {
        Ui.Changed += OnChanged;
        Theme.Changed += OnChanged;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        // The OS theme subscription (docs/nexus/08-theming.md §8.2) needs a live JS runtime, which exists only once something has rendered.
        await Theme.InitializeAsync(JS);
    }

    private void OnChanged() => InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        Ui.Changed -= OnChanged;
        Theme.Changed -= OnChanged;
    }
}
