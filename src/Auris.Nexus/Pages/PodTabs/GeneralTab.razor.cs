using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Components;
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

namespace Auris.Nexus.Pages.PodTabs;

public partial class GeneralTab
{
    [Parameter, EditorRequired] public PodInfo Pod { get; set; } = default!;

    private string _name = "";
    private string _savedName = "";
    private AudioInfo? _card;
    private bool _busy;
    private bool _confirmForget;
    private string? _error;

    private bool _nameDirty => _name != _savedName;

    protected override void OnParametersSet()
    {
        // Only re-seed the field when the *saved* name changed. A pushed pod-changed event while the user is
        // mid-edit must not overwrite what they are typing — which is exactly what re-seeding unconditionally
        // would do, since this component re-renders on every state change.
        var current = Pod.Name ?? "";
        if (current != _savedName)
        {
            _savedName = current;
            _name = current;
        }

        _card = Pod.PairedAudioId is { } id ? State.FindAudio(id) : null;
    }

    private async Task OnNameKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Enter" && _nameDirty)
        {
            await SaveNameAsync();
        }
    }

    private async Task SaveNameAsync()
    {
        _busy = true;
        _error = null;
        try
        {
            await Client.SetPodNameAsync(Pod.Serial, _name);
            _savedName = _name;
        }
        catch (NexusCommandException ex)
        {
            _error = ex.ServiceMessage ?? ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ForgetAsync()
    {
        _confirmForget = false;
        _busy = true;
        try
        {
            await Client.ForgetAsync(Pod.Serial);
            Nav.NavigateTo("/pods");
        }
        catch (NexusCommandException ex)
        {
            _error = ex.ServiceMessage ?? ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }
}
