using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Components;
using Auris.Nexus.Components.Settings;
using Auris.Nexus.Pages;
using Auris.Nexus.Pairing;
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

namespace Auris.Nexus.Pages.PodTabs;

public partial class PairingTab
{
    [Parameter, EditorRequired] public PodInfo Pod { get; set; } = default!;

    private IReadOnlyList<AudioInfo> _cards = [];
    private string? _selected;
    private string? _committed;
    private string? _message;
    private bool _failed;
    private bool _busy;

    private bool _dirty => _selected != _committed;

    protected override void OnInitialized() =>
        Subscribe(h => State.Changed += h, h => State.Changed -= h);

    protected override void OnParametersSet()
    {
        _cards = [.. State.Audio
            // Present first, then by name: a picker that sorts a disconnected card above a plugged-in one makes
            // the common choice the harder one to find.
            .OrderBy(a => !a.Present)
            .ThenBy(Display.AudioName, StringComparer.CurrentCultureIgnoreCase)];

        // Re-seed from Service only while the user has no unsaved choice — the same rule the rename field follows,
        // and for the same reason: pushed events arrive constantly and must not undo an in-progress decision.
        if (_committed != Pod.PairedAudioId && !_dirty)
        {
            _committed = Pod.PairedAudioId;
            _selected = Pod.PairedAudioId;
        }
        else
        {
            _committed = Pod.PairedAudioId;
        }
    }

    private string? OwnerOf(AudioInfo card) => card.PairedSerials.FirstOrDefault();

    private string RowSub(AudioInfo card, bool isCurrent)
    {
        var kind = T[card.Flow == AudioFlow.Capture ? "AudioFlow_Capture" : "AudioFlow_Render"].Value;

        var note = isCurrent ? T["Pairing_CurrentlyPaired"].Value
            : !card.Present ? T["Pairing_NotPluggedIn"].Value
            : card.PairedSerials.Count == 0 ? T["Pairing_Unassigned"].Value
            : null;

        return note is null ? kind : $"{kind} · {note}";
    }

    private void Select(string? audioId)
    {
        _selected = audioId;
        _message = null;
    }

    private void Reset()
    {
        _selected = _committed;
        _message = null;
    }

    private async Task SaveAsync()
    {
        _busy = true;
        _message = null;

        var outcome = _selected is { } audioId
            ? await Pairing.PairAsync(Pod.Serial, audioId)
            : await Pairing.UnpairAsync(Pod.Serial);

        _busy = false;
        _failed = !outcome.Succeeded;

        if (!outcome.Succeeded)
        {
            _message = T["Error_CommandFailed", outcome.Error ?? ""];
            return;
        }

        _committed = _selected;

        // Say so when a card was taken from another Pod: that Pod just silently changed state on a page the user
        // is not looking at, and a quiet success would leave them to discover it later.
        if (outcome.StolenFrom is { } stolen && State.FindPod(stolen) is { } previous)
        {
            _message = T["Pairing_Stolen", Display.PodName(previous)];
        }
    }
}
