#if AURIS_DEV_TOOLS
using System.Globalization;
using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Components;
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
using PodBuildType = Auris.Contracts.Protocol.PodBuildType;
using PodBuildTypes = Auris.Contracts.Protocol.PodBuildTypes;

namespace Auris.Nexus.Pages.PodTabs;

public partial class DebugTab
{
    [Parameter, EditorRequired] public PodInfo Pod { get; set; } = default!;

    private readonly Dictionary<string, string> _edits = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<PodTunableInfo> _tunables = [];
    private string? _tunablesError;
    private string? _error;
    private string _serial = "";
    private int _volume = 50;
    private bool _muted;
    private bool _busy;
    private bool _confirmDrop;

    /// <summary>The Pod last reported a developer build: the only kind that takes injection (docs/root/05-interoperability.md §5.7).</summary>
    private bool PodHasDevTools => PodBuildTypes.HasDevTools(Pod.BuildType ?? PodBuildType.Release);

    protected override async Task OnParametersSetAsync()
    {
        // Only reload when the tab is actually showing a different Pod: this component re-renders on every pushed
        // state change, and re-fetching the tunables each time would throw away what the user is editing.
        if (_serial == Pod.Serial)
        {
            return;
        }

        _serial = Pod.Serial;
        _edits.Clear();
        await LoadTunablesAsync();
    }

    private async Task LoadTunablesAsync()
    {
        try
        {
            _tunables = await Client.GetPodTunablesAsync(Pod.Serial);
            _tunablesError = null;
        }
        catch (NexusCommandException ex)
        {
            // docs/nexus/07-release-variants.md §7.1: a Dev-Release Nexus against a normal-release Service gets unknown-command here, which is
            // ordinary expected behaviour rather than a fault to special-case.
            _tunables = [];
            _tunablesError = ex.ServiceMessage ?? ex.Message;
        }
    }

    /// <summary>A cleared field is a real edit — "no override" — so it is recorded, not discarded.</summary>
    private void OnTunableEdited(string key, string? value) => _edits[key] = value ?? "";

    private string Edited(PodTunableInfo tunable) =>
        _edits.TryGetValue(tunable.Key, out var edited) ? edited : tunable.Value ?? "";

    private async Task InjectVolumeAsync() => await RunAsync(() => Client.InjectVolumeAsync(Pod.Serial, _volume));

    private async Task InjectMuteAsync() => await RunAsync(() => Client.InjectMuteAsync(Pod.Serial, _muted));

    private async Task ForceResyncAsync() => await RunAsync(() => Client.ForceResyncAsync(Pod.Serial));

    private async Task DropPodAsync()
    {
        _confirmDrop = false;
        await RunAsync(() => Client.DropPodAsync(Pod.Serial));
    }

    private async Task ResetTunableAsync(PodTunableInfo tunable)
    {
        _edits.Remove(tunable.Key);
        await RunAsync(async () =>
        {
            await Client.ResetPodTunableAsync(Pod.Serial, tunable.Key);
            await LoadTunablesAsync();
        });
    }

    private async Task SaveTunablesAsync() => await RunAsync(async () =>
    {
        foreach (var (key, value) in _edits)
        {
            // A cleared field means "no override" — reset, rather than sending an empty value Service would
            // have to interpret.
            if (string.IsNullOrWhiteSpace(value))
            {
                await Client.ResetPodTunableAsync(Pod.Serial, key);
            }
            else
            {
                await Client.SetPodTunableAsync(Pod.Serial, key, value);
            }
        }

        _edits.Clear();
        await LoadTunablesAsync();
    });

    private async Task RunAsync(Func<Task> action)
    {
        _busy = true;
        _error = null;
        try
        {
            await action();
        }
        catch (NexusCommandException ex)
        {
            _error = ex.ServiceMessage ?? ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    private static string Humanize(string key)
    {
        var text = key.Replace('-', ' ').Replace('_', ' ');
        return text.Length == 0 ? key : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
    }
}
#endif
