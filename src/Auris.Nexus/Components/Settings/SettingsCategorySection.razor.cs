using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Components;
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

namespace Auris.Nexus.Components.Settings;

public partial class SettingsCategorySection
{
    [Parameter, EditorRequired] public SettingsCategoryGroup Group { get; set; } = default!;

    /// <summary>
    /// Rows that belong to this category but are not settings — Developer Tools' actions (trace, save-now,
    /// reload-state). They sit inside the same card under the same heading, so one category is one section on the
    /// page rather than a settings section plus a look-alike second one.
    /// </summary>
    [Parameter] public RenderFragment? Footer { get; set; }

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback<(SettingInfo Setting, string Value)> OnChanged { get; set; }

    [Parameter] public EventCallback<SettingInfo> OnReset { get; set; }
}
