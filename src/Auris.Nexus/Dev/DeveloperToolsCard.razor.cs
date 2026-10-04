#if AURIS_DEV_TOOLS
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

public partial class DeveloperToolsCard
{
    [Parameter] public EventCallback<string> OnError { get; set; }

    private bool _busy;
    private bool _confirmReload;

    protected override void OnInitialized() =>
        Subscribe(h => Ui.Changed += h, h => Ui.Changed -= h);

    // Docked, as docs/nexus/07-release-variants.md §7.3 says Open does — at the last docked position rather than always the bottom.
    private void OpenTrace() => Ui.TraceDock = Ui.TraceDockPreference;

    private async Task SaveNowAsync()
    {
        _busy = true;
        try
        {
            await Client.SaveNowAsync();
        }
        catch (NexusCommandException ex)
        {
            await OnError.InvokeAsync(ex.ServiceMessage ?? ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ReloadStateAsync()
    {
        _confirmReload = false;
        _busy = true;
        try
        {
            await Client.ReloadStateAsync();
        }
        catch (NexusCommandException ex)
        {
            await OnError.InvokeAsync(ex.ServiceMessage ?? ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }
}
#endif
