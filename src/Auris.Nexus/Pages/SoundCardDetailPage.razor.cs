using Auris.Contracts.Pipe;
using Auris.Nexus.Components;
using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Pages;

public partial class SoundCardDetailPage
{
#if AURIS_DEV_TOOLS
    private static readonly bool DevToolsBuild = true;
#else
    private static readonly bool DevToolsBuild = false;
#endif

    [Parameter] public string AudioId { get; set; } = "";

    [Parameter] public string? Tab { get; set; }

    private AudioInfo? _card;
    private string _name = "";
    private string _tab = "general";

    protected override void OnInitialized()
    {
        Subscribe(h => State.Changed += h, h => State.Changed -= h);
        Subscribe(h => Theme.Changed += h, h => Theme.Changed -= h);
    }

    protected override void OnParametersSet()
    {
        var id = Uri.UnescapeDataString(AudioId);
        _card = State.FindAudio(id);
        _name = _card is null ? id : Display.AudioName(_card);

        // An unknown tab in a stale link or a typed URL lands on General rather than on a blank body.
        _tab = Tab?.ToLowerInvariant() == "pairing" ? "pairing" : "general";
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // This page draws its own shell (no nav rail), so it owns the theme attachment MainLayout would otherwise do.
        if (firstRender)
        {
            await Theme.InitializeAsync(JS);
        }
    }

    private void Go(string tab) => Nav.NavigateTo($"/cards/{Uri.EscapeDataString(AudioId)}/{tab}");

    private string SubLine(AudioInfo card)
    {
        var kind = T[card.Flow == AudioFlow.Capture ? "AudioFlow_Capture" : "AudioFlow_Render"].Value;
        var where = card.Slot ?? card.EndpointId ?? card.Id;
        return T["CardDetail_SubLine", kind, where];
    }
}
