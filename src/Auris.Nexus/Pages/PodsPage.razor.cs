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

public partial class PodsPage
{
    private IReadOnlyList<PodInfo> _all = [];
    private IReadOnlyList<RejectedDeviceInfo> _rejected = [];
    private string _filter = "";
    private bool _rescanning;

    /// <summary>The Create Pod dialog is open (docs/nexus/11-updates.md §11).</summary>
    private bool _creating;
    private bool _showRejected;

    protected override async Task OnInitializedAsync()
    {
        Subscribe(h => State.Changed += h, h => State.Changed -= h);
        Client.RejectedChanged += OnRejectedChanged;
        Refresh();
        await LoadRejectedAsync();
    }

    // Service pushes the whole list whenever it changes, so a device freed or replugged while this page is open
    // leaves the strip at once instead of when the page is next opened. Raised on the pipe's read loop.
    private void OnRejectedChanged(IReadOnlyList<RejectedDeviceInfo> devices) => InvokeAsync(() =>
    {
        _rejected = devices;
        StateHasChanged();
    });

    protected override void OnDisposing() => Client.RejectedChanged -= OnRejectedChanged;

    protected override void OnParametersSet() => Refresh();

    private void Refresh() =>
        _all = [.. State.Pods
            // Present Pods first, then alphabetical: a registry sorted purely by name buries the one you just
            // plugged in among the ones you have not seen in weeks.
            .OrderBy(p => StatusPresentation.IsAbsent(p.Status))
            .ThenBy(Display.PodName, StringComparer.CurrentCultureIgnoreCase)];

    private IEnumerable<PodInfo> Filtered()
    {
        if (string.IsNullOrWhiteSpace(_filter))
        {
            return _all;
        }

        // Serial as well as name: the serial is what is printed on the thing in your hand.
        return _all.Where(p =>
            Display.PodName(p).Contains(_filter, StringComparison.CurrentCultureIgnoreCase) ||
            p.Serial.Contains(_filter, StringComparison.OrdinalIgnoreCase));
    }

    private string SubLine(PodInfo pod, AudioInfo? card)
    {
        var suffix = card is null
            ? T["Pods_NotPaired"].Value
            : card.Present ? Display.AudioName(card) : T["Dashboard_CardNotPresent", Display.AudioName(card)].Value;

        // The serial only when the title is not already it — an unnamed Pod's title *is* its serial, and repeating
        // it read as "AUR-3B77E0 AUR-3B77E0".
        return string.IsNullOrWhiteSpace(pod.Name) ? suffix : $"{pod.Serial} · {suffix}";
    }

    private void Open(PodInfo pod) => Nav.NavigateTo($"/pods/{Uri.EscapeDataString(pod.Serial)}");

    // Literal keys, not an interpolated one, so UiTextTests sees each of them. The raw enum name used to be shown here.
    private string CategoryLabel(RejectionCategory category) => category switch
    {
        RejectionCategory.InUse => T["Pods_RejectedInUse"],
        RejectionCategory.NotAPod => T["Pods_RejectedNotAPod"],
        RejectionCategory.NoControlChannel => T["Pods_RejectedNoControlChannel"],
        _ => T["Pods_RejectedOpenFailed"],
    };

    private async Task RescanAsync()
    {
        _rescanning = true;
        try
        {
            await Client.ReEnumerateAsync(pods: true);
            await LoadRejectedAsync();
        }
        catch (NexusCommandException)
        {
            // Nothing to say beyond what the list already shows.
        }
        finally
        {
            _rescanning = false;
        }
    }

    private async Task LoadRejectedAsync()
    {
        try
        {
            _rejected = await Client.ListRejectedAsync();
        }
        catch (NexusCommandException)
        {
            _rejected = [];
        }
    }

    private void OpenCreate() => _creating = true;

    private void CloseCreate() => _creating = false;
}
