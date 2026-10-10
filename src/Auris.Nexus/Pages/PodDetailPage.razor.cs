using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Components;
using Auris.Nexus.Components.Settings;
using Auris.Nexus.Pages.PodTabs;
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

namespace Auris.Nexus.Pages;

public partial class PodDetailPage
{
    [Parameter] public string Serial { get; set; } = "";

    [Parameter] public string? Tab { get; set; }

    private PodInfo? _pod;
    private PairStateInfo? _pair;

    /// <summary>
    /// The stale-input guard (docs/service/03-macro-architecture.md §3.15, docs/service/21-pipe-surface-audit.md §21) as developer information — Dev-Release and Debug only. A normal
    /// release says nothing about it: nothing on this page lets the user act on it, and it clears by itself.
    /// </summary>
#if AURIS_DEV_TOOLS
    private bool ShowStaleInputGuard => _pair is { SwallowingStaleInput: true };
#else
    private static bool ShowStaleInputGuard => false;
#endif

    /// <summary>
    /// The pairing waits for the Pod to come back. Not said while the Pod updates or sits in its loader: the status pill
    /// already says why it is away, and "not connected" would read as the update losing the Pod.
    /// </summary>
    private bool ShowSuspendedNote =>
        _pair is { ChannelState: PairChannelState.Suspended }
        && _pod?.Status is not (PodStatus.Updating or PodStatus.WaitingForLoader or PodStatus.InLoader);

    private string _name = "";
    private string _tab = "general";

#if AURIS_DEV_TOOLS
    private static readonly bool DevToolsBuild = true;

    private static RenderFragment DebugTab(PodInfo pod) => builder =>
    {
        builder.OpenComponent<Auris.Nexus.Pages.PodTabs.DebugTab>(0);
        builder.AddComponentParameter(1, nameof(Auris.Nexus.Pages.PodTabs.DebugTab.Pod), pod);
        builder.CloseComponent();
    };
#else
    private static readonly bool DevToolsBuild = false;

    // Absent, not refused (docs/nexus/07-release-variants.md §7.1): in a Release build the tab is never offered and the component does not exist.
    private static RenderFragment DebugTab(PodInfo pod) => _ => { };
#endif

    protected override void OnInitialized()
    {
        Subscribe(h => State.Changed += h, h => State.Changed -= h);
        Subscribe(h => Theme.Changed += h, h => Theme.Changed -= h);
    }

    protected override void OnParametersSet()
    {
        var serial = Uri.UnescapeDataString(Serial);
        _pod = State.FindPod(serial);
        _pair = State.FindPair(serial);
        _name = _pod is null ? serial : Display.PodName(_pod);

        var requested = Tab?.ToLowerInvariant() ?? "general";

        // A Release build reaching /debug by a stale link or a typed URL lands on General rather than on a blank
        // tab body — the route exists, the tab does not.
        var known = requested is "pairing" or "firmware" or "general"
            || (requested == "debug" && DevToolsBuild);

        _tab = known ? requested : "general";
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // This page draws its own shell (no nav rail), so it also owns the theme attachment MainLayout
        // would otherwise have done — a detail page opened straight from a link is a legitimate first render.
        if (firstRender)
        {
            await Theme.InitializeAsync(JS);
        }
    }

    private bool _reconnecting;

    /// <summary>
    /// Only the request is awaited: the reconnection itself shows in the pill, which Service pushes through handshaking
    /// and back like any other state (docs/nexus/04-communication.md §4). A refusal needs no message — it can only mean the Pod left or is already
    /// handshaking, and the pill says so.
    /// </summary>
    private async Task ReconnectAsync()
    {
        if (_pod is null)
        {
            return;
        }

        _reconnecting = true;
        try
        {
            await Client.ReconnectPodAsync(_pod.Serial);
        }
        catch (NexusCommandException)
        {
        }
        finally
        {
            _reconnecting = false;
        }
    }

    private void Go(string tab) => Nav.NavigateTo($"/pods/{Uri.EscapeDataString(Serial)}/{tab}");

    /// <summary>
    /// docs/nexus/05-screens.md §5.3's header wording: a live Pod reads "Connected" rather than repeating the pairing state the page is
    /// already about. Anything that is genuinely a fault keeps its own word.
    /// </summary>
    private string StatusWord(PodInfo pod) => pod.Status switch
    {
        PodStatus.Paired => T["PodStatus_Connected"],
        PodStatus.Orphaned => T["PodStatus_Connected"],
        _ => T[StatusPresentation.For(pod.Status).LabelKey],
    };

    private string SubLine(PodInfo pod) =>
        pod.ProtocolVersion is { } protocol && pod.FirmwareVersion is { } firmware
            ? T["PodDetail_SubLine", pod.Serial, protocol, firmware]
            : T["PodDetail_SubLineUnknown", pod.Serial];

    /// <summary>
    /// docs/service/06-entity-lifecycle.md §6.6 reports the two halves separately so a client can say *which* side is missing, rather than only that
    /// the pair is down. Saying "waiting" without saying for what is the version of this that helps nobody.
    /// </summary>
    private string SuspendedReason(PairStateInfo pair) => (pair.PodLive, pair.AudioPresent) switch
    {
        (false, false) => T["Pairing_BothMissing"],
        (false, true) => T["Pairing_PodNotLive"],
        _ => T["Pairing_AudioNotPresent"],
    };
}
