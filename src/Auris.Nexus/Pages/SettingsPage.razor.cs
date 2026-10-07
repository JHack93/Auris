using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Components;
using Auris.Nexus.Components.Settings;
using Auris.Nexus.Hosting;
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

public partial class SettingsPage
{
    private IReadOnlyList<SettingsCategoryGroup> _groups = [];
    private bool _loaded;
    private bool _busy;
    private UiError? _error;
    private bool _promptRestart;

    [Inject] private RestartCoordinator Restart { get; set; } = default!;

#if AURIS_DEV_TOOLS
    private static readonly bool DevToolsBuild = true;
#else
    private static readonly bool DevToolsBuild = false;
#endif

    protected override async Task OnInitializedAsync()
    {
        Subscribe(h => State.Changed += h, h => State.Changed -= h);

        try
        {
            await Settings.LoadAsync();
        }
        catch (NexusCommandException ex)
        {
            // Nexus's own local settings still loaded, so the page is worth showing even when Service's half
            // could not be fetched — a settings screen that refuses to open because the pipe hiccuped is worse
            // than one that is briefly short of a category.
            _error = new UiError(T["Error_CommandFailed"], ex.ServiceMessage ?? ex.Message);
        }

        _groups = Settings.Grouped();
        _loaded = true;
    }

    protected override void OnParametersSet()
    {
        if (_loaded)
        {
            // setting-changed events land in the state mirror; re-grouping picks them up without a re-query.
            _groups = Settings.Grouped();
        }
    }

    private async Task ApplyAsync((SettingInfo Setting, string Value) change)
    {
        _busy = true;
        _error = null;
        try
        {
            await Settings.ApplyAsync(change.Setting, change.Value);
            PromptIfRestartPending(change.Setting);
        }
        catch (NexusCommandException ex)
        {
            _error = new UiError(T["Error_CommandFailed"], ex.ServiceMessage ?? ex.Message);
        }
        finally
        {
            _busy = false;
            _groups = Settings.Grouped();
        }
    }

    private async Task ResetAsync(SettingInfo setting)
    {
        _busy = true;
        _error = null;
        try
        {
            await Settings.ResetAsync(setting);
            PromptIfRestartPending(setting);
        }
        catch (NexusCommandException ex)
        {
            _error = new UiError(T["Error_CommandFailed"], ex.ServiceMessage ?? ex.Message);
        }
        finally
        {
            _busy = false;
            _groups = Settings.Grouped();
        }
    }

    /// <summary>
    /// Asked only when this change needs a restart and one is actually pending afterwards — setting a value back to the
    /// one already running clears the pending state instead, and must not prompt.
    /// </summary>
    private void PromptIfRestartPending(SettingInfo changed) =>
        _promptRestart = changed.RequiresRestart && Restart.AnyPending;

    private async Task RestartNowAsync()
    {
        _promptRestart = false;
        _busy = true;
        _error = await Restart.RestartNowAsync() is { } failure ? new UiError(T[failure]) : null;
        _busy = false;
    }

    /// <summary>
    /// docs/nexus/07-release-variants.md §7.2's Developer Tools actions — the trace terminal's one entry point, plus save-now and reload-state,
    /// which are global rather than Pod-scoped and so belong here rather than on a Pod's Debug tab. They are
    /// commands, not settings, which is why they are a fragment beside the generic renderer rather than rows
    /// inside it: SettingRow renders values, and a button that does something is not a value.
    /// </summary>
    private RenderFragment? DeveloperActions =>
#if AURIS_DEV_TOOLS
        builder =>
        {
            builder.OpenComponent<DeveloperToolsCard>(0);
            builder.AddComponentParameter(1, nameof(DeveloperToolsCard.OnError),
                EventCallback.Factory.Create<string>(this, e => _error = new UiError(T["Error_CommandFailed"], e)));
            builder.CloseComponent();
        };
#else
        null;
#endif

    /// <summary>
    /// The actions render inside the Developer category's card, so that category must exist whenever there are
    /// actions to show — even in the unlikely build where it has no settings of its own.
    /// </summary>
    private IEnumerable<SettingsCategoryGroup> WithDeveloperGroup(IReadOnlyList<SettingsCategoryGroup> groups) =>
        DeveloperActions is null || groups.Any(g => g.Category == SettingCategory.Developer)
            ? groups
            : [.. groups, new SettingsCategoryGroup(SettingCategory.Developer, [])];
}
