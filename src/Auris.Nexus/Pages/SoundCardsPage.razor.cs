using Auris.Contracts.Pipe;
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

public partial class SoundCardsPage
{
    private IReadOnlyList<AudioInfo> _all = [];
    private string _filter = "";
    private bool _rescanning;

    protected override void OnInitialized()
    {
        Subscribe(h => State.Changed += h, h => State.Changed -= h);
        Refresh();
    }

    protected override void OnParametersSet() => Refresh();

    private void Refresh() =>
        _all = [.. State.Audio
            .OrderBy(a => !a.Present)
            // Microphones first: they are the reason this product exists (root CLAUDE.md §2), and an output endpoint is
            // usually already covered by the keyboard's own media keys.
            .ThenBy(a => a.Flow == AudioFlow.Capture ? 0 : 1)
            .ThenBy(Display.AudioName, StringComparer.CurrentCultureIgnoreCase)];

    private IEnumerable<AudioInfo> Filtered() =>
        string.IsNullOrWhiteSpace(_filter)
            ? _all
            : _all.Where(a => Display.AudioName(a).Contains(_filter, StringComparison.CurrentCultureIgnoreCase));

    private string RowSub(AudioInfo card)
    {
        // The flow only: whether it is plugged in is the pill's to say (backlog J12).
        return T[card.Flow == AudioFlow.Capture ? "AudioFlow_Capture" : "AudioFlow_Render"].Value;
    }

    private void Open(AudioInfo card) => Nav.NavigateTo($"/cards/{Uri.EscapeDataString(card.Id)}");

    private async Task RescanAsync()
    {
        _rescanning = true;
        try
        {
            await Client.ReEnumerateAsync(audio: true);
        }
        catch (NexusCommandException)
        {
            // Same as Pods: a failed rescan leaves the list exactly as the user already sees it.
        }
        finally
        {
            _rescanning = false;
        }
    }
}
