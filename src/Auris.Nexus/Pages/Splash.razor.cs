using Auris.Nexus.Client;
using Auris.Nexus.Components;
using Auris.Nexus.Components.Settings;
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

namespace Auris.Nexus.Pages;

public partial class Splash
{
    private string _status = "";
    private UiError? _error;
    private bool _started;

    protected override void OnInitialized()
    {
        _status = T["Splash_LoadingSettings"];
        Startup.Progress += OnProgress;
    }

    protected override void OnDisposing() => Startup.Progress -= OnProgress;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        // The theme is resolved before anything is drawn for real, so the splash never flashes light and then
        // repaints dark on a machine set to dark (docs/nexus/08-theming.md §8.2).
        await Theme.InitializeAsync(JS);

        if (!_started)
        {
            _started = true;
            await RunAsync();
        }
    }

    private async Task RunAsync()
    {
        _error = null;
        StateHasChanged();

        var result = await Startup.RunAsync();

        if (!result.Succeeded)
        {
            _error = new UiError(T[result.ErrorKey ?? "Splash_ErrorConnect"], result.Error);
            _status = T["Splash_Failed"];

            // Not optional: RunAsync is reached from OnAfterRenderAsync as well as from the Retry button, and only
            // an event handler re-renders by itself. Without this the first failure never reached the screen — the
            // splash sat on its last progress line forever, which is exactly the hang this screen exists to rule out.
            StateHasChanged();
            return;
        }

        // docs/nexus/03-lifecycle.md §3.3 step 4: the main window opens already populated. StartupSequence has applied the snapshot, so the
        // Dashboard's first render is the real state — never an empty grid that fills in a moment later.
        Shell.ShowMain();
    }

    private void OnProgress(StartupStep step) => InvokeAsync(() =>
    {
        _status = step switch
        {
            StartupStep.LoadingSettings => T["Splash_LoadingSettings"],
            StartupStep.StartingService => T["Splash_StartingService"],
            StartupStep.Connecting => T["Splash_Connecting"],
            StartupStep.Hydrating => T["Splash_Hydrating"],
            _ => T["Splash_Ready"],
        };

        StateHasChanged();
    });
}
