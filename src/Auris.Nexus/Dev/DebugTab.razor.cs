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
    private PodInfo? _shownPod;
    private int _volume = 50;
    private bool _muted;
    private bool _busy;
    private bool _confirmDrop;

    /// <summary>The Pod last reported a developer build: the only kind that takes injection (docs/root/05-interoperability.md §5.7).</summary>
    private bool PodHasDevTools => PodBuildTypes.HasDevTools(Pod.BuildType ?? PodBuildType.Release);

    /// <summary>The tunables in the contract's order, one group per firmware group (link, input), any ungrouped last.</summary>
    private IEnumerable<IGrouping<string?, PodTunableInfo>> TunableGroups =>
        _tunables.GroupBy(t => t.Group).OrderBy(g => g.Key is null);

    private bool HasInvalidEdit => _tunables.Any(t => !InRange(t, Edited(t)));

    protected override async Task OnParametersSetAsync()
    {
        var previous = _shownPod;
        _shownPod = Pod;

        if (previous?.Serial != Pod.Serial)
        {
            _edits.Clear();
            await LoadTunablesAsync();
        }
        else if (!ReferenceEquals(previous, Pod) && !OnlyVolumeChanged(previous, Pod))
        {
            // A pod-changed push for this Pod: a transfer's echo (which changes nothing else in PodInfo), a reconnect,
            // a status change. Re-read what Service reports; unsaved edits are kept, they sit on top of it.
            await LoadTunablesAsync();
        }
    }

    /// <summary>
    /// Volume and mute pushes arrive on every arc step while the user drags; they say nothing about tunables, so they
    /// do not cost a pipe round trip each. Anything else — including a push identical to the last, which is what an
    /// echo looks like from here — does.
    /// </summary>
    private static bool OnlyVolumeChanged(PodInfo previous, PodInfo current) =>
        previous != current && previous with { Volume = current.Volume, Muted = current.Muted } == current;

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
    private void OnTunableEdited(string key, string? value) => _edits[key] = value?.Trim() ?? "";

    private string Edited(PodTunableInfo tunable) =>
        _edits.TryGetValue(tunable.Key, out var edited) ? edited : tunable.Value ?? "";

    /// <summary>
    /// Service refuses a value outside the key's range rather than clamping it (docs/service/19-per-pod-overrides.md §19.1), so Nexus checks
    /// first and does not send it: what was typed is never silently replaced by another number.
    /// </summary>
    private static bool InRange(PodTunableInfo tunable, string text) =>
        string.IsNullOrWhiteSpace(text)
        || (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && value >= tunable.Min && value <= tunable.Max);

    private string OutOfRangeHint(PodTunableInfo tunable) => T["Dev_TunableOutOfRange", tunable.Min, tunable.Max];

    /// <summary>What the Pod should be running on: the saved override, or its own default.</summary>
    private static string Expected(PodTunableInfo tunable) => tunable.Value ?? tunable.PodDefault;

    /// <summary>The Pod's echo differs from what it was sent: it clamped the value, or the save has not reached it.</summary>
    private static bool AdoptedDiffers(PodTunableInfo tunable) =>
        tunable.Adopted is { } adopted && !SameNumber(adopted, Expected(tunable));

    private static bool SameNumber(string a, string b) =>
        double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
        && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
            ? x == y
            : string.Equals(a, b, StringComparison.Ordinal);

    private string GroupLabel(string? group) => group switch
    {
        "link" => T["Dev_TunablesGroupLink"],
        "input" => T["Dev_TunablesGroupInput"],
        _ => T["Dev_TunablesGroupOther"],
    };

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

    private async Task ResetAllTunablesAsync()
    {
        _edits.Clear();
        await RunAsync(async () =>
        {
            await Client.ResetPodTunableAsync(Pod.Serial);
            await LoadTunablesAsync();
        });
    }

    private async Task SaveTunablesAsync() => await RunAsync(async () =>
    {
        // Each command is a save, and each save sends the Pod the whole set (docs/service/19-per-pod-overrides.md §19.2); the last one's
        // transfer carries every edit made here.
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
