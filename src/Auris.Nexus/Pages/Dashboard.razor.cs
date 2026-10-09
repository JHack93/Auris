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

public partial class Dashboard
{
    private IReadOnlyList<PodInfo> _live = [];
    private bool _rescanning;

    /// <summary>
    /// Which side is out of date, from the two protocol versions (docs/service/16-pod-protocol.md §16.2 derives the
    /// direction the same way, without a reason code): a Pod newer than Service needs Auris updated, not its
    /// firmware. "Update firmware" for a Pod that is ahead would send the user to fix the wrong thing.
    /// </summary>
    private string IncompatibleCaptionKey(PodInfo pod) =>
        pod.ProtocolVersion is { } podVersion
        && State.ServiceStatus?.ProtocolVersion is { } serviceVersion
        && podVersion > serviceVersion
            ? "Dashboard_UpdateAuris"
            : "Dashboard_UpdateFirmware";

    /// <summary>
    /// Where the preview itself leads, decided by what it shows (docs/nexus/05-screens.md §5.1): a firmware update, paired or not, to the
    /// Firmware tab; an unpaired Pod's "+" to pairing; anything else nowhere of its own (null), so the click falls through to the card.
    /// The checks run in the order <see cref="DevicePreview"/> resolves its state, so the target always matches the picture.
    /// </summary>
    private static string? PreviewTarget(PodInfo pod) =>
        pod.Status == PodStatus.Incompatible ? null
        : StatusPresentation.IsInFirmwareUpdate(pod.Status) ? $"/pods/{Uri.EscapeDataString(pod.Serial)}/firmware"
        : pod.PairedAudioId is null ? $"/pods/{Uri.EscapeDataString(pod.Serial)}/pairing"
        : null;

    protected override void OnInitialized()
    {
        Subscribe(h => State.Changed += h, h => State.Changed -= h);
        Refresh();
    }

    protected override void OnParametersSet() => Refresh();

    private void Refresh() => _live = [.. State.LivePods.OrderBy(Display.PodName, StringComparer.CurrentCultureIgnoreCase)];

    private async Task RescanAsync()
    {
        _rescanning = true;
        try
        {
            await Client.ReEnumerateAsync();
        }
        catch (NexusCommandException)
        {
            // A failed rescan is not worth a dialog here: whatever it would have found simply still is not listed,
            // which is the state the user is already looking at.
        }
        finally
        {
            _rescanning = false;
        }
    }
}
