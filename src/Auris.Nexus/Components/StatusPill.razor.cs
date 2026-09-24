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

public partial class StatusPill
{
    /// <summary>Supply exactly one of these two; the Pod form is the one that can show a StatusDetail tooltip.</summary>
    [Parameter] public PodInfo? Pod { get; set; }

    [Parameter] public AudioInfo? Audio { get; set; }

    [Parameter] public bool IconOnly { get; set; }

    /// <summary>Overrides the word — for the Pod detail header, which says "Connected" rather than "Paired".</summary>
    [Parameter] public string? LabelOverride { get; set; }

    private StatusLook _look;
    private string _label = "";
    private string _tooltip = "";

    protected override void OnParametersSet()
    {
        _look = Pod is { } pod ? StatusPresentation.For(pod.Status)
            : Audio is { } audio ? StatusPresentation.For(audio.Status)
            : StatusPresentation.For(PodStatus.Orphaned);

        _label = LabelOverride ?? T[_look.LabelKey];
        _tooltip = Pod is { } p ? StatusPresentation.Tooltip(p, _label) : _label;
    }
}
