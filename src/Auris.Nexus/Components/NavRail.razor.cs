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

public partial class NavRail
{
    private static readonly NavItem[] Items =
    [
        new("/dashboard", IconName.Dashboard, "Nav_Dashboard"),
        new("/pods", IconName.Pods, "Nav_Pods"),
        new("/cards", IconName.SoundCards, "Nav_SoundCards"),
        new("/settings", IconName.Settings, "Nav_Settings"),

        // docs/nexus/05-screens.md §5.8: pinned to the very bottom of the rail, apart from the destinations above it.
        new("/info", IconName.Info, "Nav_Info", PinnedBottom: true),
    ];

    protected override void OnInitialized() => Nav.LocationChanged += OnLocationChanged;

    protected override void OnDisposing() => Nav.LocationChanged -= OnLocationChanged;

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e) => InvokeAsync(StateHasChanged);

    private bool IsActive(string href)
    {
        var path = "/" + Nav.ToBaseRelativePath(Nav.Uri).Split('?')[0].TrimEnd('/');

        // Dashboard is the only exact match; every other section stays lit while you are inside one of its
        // detail pages, which is what makes "where am I" answerable from the rail alone.
        return path.StartsWith(href, StringComparison.OrdinalIgnoreCase);
    }

    private readonly record struct NavItem(string Href, IconName Icon, string LabelKey, bool PinnedBottom = false);
}
