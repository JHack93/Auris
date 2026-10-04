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

using Auris.Nexus.Components.Icons;

namespace Auris.Nexus.Components;

public partial class DevicePreview
{
    [Parameter, EditorRequired] public PodInfo Pod { get; set; } = default!;

    /// <summary>The live values. Null for a Pod with no pair, or one whose pair has not been hydrated yet.</summary>
    [Parameter] public PairStateInfo? Pair { get; set; }

    [Parameter] public bool Dimmed { get; set; }

    /// <summary>The paired card's direction, for the icon: a microphone for capture, a speaker for output.</summary>
    [Parameter] public AudioFlow? Flow { get; set; }

    /// <summary>
    /// Whether an unpaired preview is also the way to pair (the Dashboard's cards): it then shows "+", an action.
    /// Elsewhere it only states that no card is paired.
    /// </summary>
    [Parameter] public bool PairShortcut { get; set; }

    private PreviewState _state;
    private IconName _icon = IconName.Microphone;
    private IconName _mutedIcon = IconName.MicrophoneMuted;
    private bool _muted;
    private int _percent;
    private bool _changing;
    private string _screenClass = "arc-idle";
    private string _dash = "0 100";

    // 270° on a radius-48 circle in a 100-unit box, from bottom-left (135°) clockwise over the top to bottom-right.
    private const string ArcPath = "M16.06 83.94A48 48 0 1 1 83.94 83.94";

    protected override void OnParametersSet()
    {
        // The flow picks the glyph in both states: a speaker for output, a microphone for capture.
        _icon = Flow == AudioFlow.Render ? IconName.Speaker : IconName.Microphone;
        _mutedIcon = Flow == AudioFlow.Render ? IconName.SpeakerMuted : IconName.MicrophoneMuted;
        _state = Resolve();
        _muted = Pair?.Muted ?? false;
        _changing = Pair?.IsChangeInProgress ?? false;

        // Volume arrives 0..1 from Core Audio's scalar; the arc and the caption both want percent.
        var volume = Pair?.Volume ?? 0;
        _percent = (int)Math.Round(Math.Clamp(volume, 0, 1) * 100);

        _dash = _percent.ToString(CultureInfo.InvariantCulture) + " 100";
        _screenClass = _state switch
        {
            // An arc standing in for the Pod's own arc control, filled to the current volume
            // (DevicePreview.razor.css). Muted, the arc still shows where the volume is, in the danger tone,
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

        // A firmware update (docs/nexus/11-updates.md §11): the Pod shows its own updating screen, or nothing, and has no values to mirror.
        if (StatusPresentation.IsInFirmwareUpdate(Pod.Status))
        {
            return PreviewState.Firmware;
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
        Firmware,
        Waiting,
        Unpaired,
        Faulted,
    }
}
