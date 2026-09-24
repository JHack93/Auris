using System.Globalization;
using Auris.Contracts.Pipe;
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

public partial class DevicePreview
{
    [Parameter, EditorRequired] public PodInfo Pod { get; set; } = default!;

    /// <summary>The live values. Null for a Pod with no pair, or one whose pair has not been hydrated yet.</summary>
    [Parameter] public PairStateInfo? Pair { get; set; }

    [Parameter] public bool Dimmed { get; set; }

    /// <summary>The paired card's direction, for the icon: a microphone for capture, a speaker for output.</summary>
    [Parameter] public AudioFlow? Flow { get; set; }

    private PreviewState _state;
    private string _icon = "microphone";
    private bool _muted;
    private int _percent;
    private bool _changing;
    private string _screenClass = "arc-idle";
    private string _level = "0%";

    protected override void OnParametersSet()
    {
        // The flow picks the glyph in both states: "speaker"/"speaker-muted", "microphone"/"microphone-muted".
        _icon = Flow == AudioFlow.Render ? "speaker" : "microphone";
        _state = Resolve();
        _muted = Pair?.Muted ?? false;
        _changing = Pair?.IsChangeInProgress ?? false;

        // Volume arrives 0..1 from Core Audio's scalar; the arc and the caption both want percent.
        var volume = Pair?.Volume ?? 0;
        _percent = (int)Math.Round(Math.Clamp(volume, 0, 1) * 100);

        _level = _percent.ToString(CultureInfo.InvariantCulture) + "%";
        _screenClass = _state switch
        {
            // A conic gradient standing in for the Pod's own arc control, with the filled sweep at the current
            // volume (DevicePreview.razor.css). Muted, the arc still shows where the volume is, in the danger tone,
            // because the value has not changed — only whether it is being heard.
            PreviewState.Live => _muted ? "arc-muted" : "arc-live",
            PreviewState.Faulted => "arc-faulted",
            _ => "arc-idle",
        };
    }

    private PreviewState Resolve()
    {
        // A Pod that cannot talk to a card at all outranks whatever the pair last said.
        if (Pod.Status is PodStatus.Incompatible)
        {
            return PreviewState.Faulted;
        }

        // The Pod itself is not here (Pods list, a detail page): nothing on its screen to mirror, and "waiting"
        // would suggest values are about to arrive.
        if (Pod.Status is PodStatus.Disconnected)
        {
            return PreviewState.PodOffline;
        }

        if (Pod.PairedAudioId is null)
        {
            return PreviewState.Unpaired;
        }

        if (Pod.Status is PodStatus.PairedAudioUnavailable || Pair is { AudioPresent: false })
        {
            return PreviewState.NoCard;
        }

        // Paired and the card is there, but no live values: not hydrated yet, or the channel is suspended with both
        // sides present (a pair still coming up, or one whose endpoint failed to open). Saying "no card" here was
        // untrue — the card is right there — so it gets its own neutral state rather than a wrong value.
        return Pair?.Volume is null ? PreviewState.Waiting : PreviewState.Live;
    }

    private enum PreviewState
    {
        Live,
        NoCard,
        PodOffline,
        Waiting,
        Unpaired,
        Faulted,
    }
}
