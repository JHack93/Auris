using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Components;
using Auris.Nexus.Components.Settings;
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

namespace Auris.Nexus.Pages;

public partial class SoundCardDetailPage
{
#if AURIS_DEV_TOOLS
    private static readonly bool DevToolsBuild = true;
#else
    private static readonly bool DevToolsBuild = false;
#endif

    [Parameter] public string AudioId { get; set; } = "";

    private AudioInfo? _card;
    private PodInfo? _owner;
    private IReadOnlyList<PodInfo> _pods = [];
    private string _name = "";
    private string _nameField = "";
    private string _savedName = "";
    private string? _selected;
    private string? _committed;
    private string? _message;
    private bool _failed;
    private bool _busy;

    private bool _dirty => _selected != _committed;

    private bool _nameDirty => _nameField != _savedName;

    protected override void OnInitialized()
    {
        Subscribe(h => State.Changed += h, h => State.Changed -= h);
        Subscribe(h => Theme.Changed += h, h => Theme.Changed -= h);
    }

    protected override void OnParametersSet()
    {
        var id = Uri.UnescapeDataString(AudioId);
        _card = State.FindAudio(id);
        _name = _card is null ? id : Display.AudioName(_card);

        _owner = _card?.PairedSerials.FirstOrDefault() is { } serial ? State.FindPod(serial) : null;

        // Every Pod, including disconnected ones — the same "no precondition" rule the card picker follows (§6).
        _pods = [.. State.Pods
            .OrderBy(p => StatusPresentation.IsAbsent(p.Status))
            .ThenBy(Display.PodName, StringComparer.CurrentCultureIgnoreCase)];

        if (!_dirty)
        {
            _selected = _owner?.Serial;
        }

        _committed = _owner?.Serial;

        var currentName = _card?.Name ?? "";
        if (currentName != _savedName)
        {
            _savedName = currentName;
            _nameField = currentName;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            await Theme.InitializeAsync(JS);
        }
    }

    private string SubLine(AudioInfo card)
    {
        var kind = T[card.Flow == AudioFlow.Capture ? "AudioFlow_Capture" : "AudioFlow_Render"].Value;
        var where = card.Slot ?? card.EndpointId ?? card.Id;
        return T["CardDetail_SubLine", kind, where];
    }

    private string PodSub(PodInfo pod, bool isCurrent, bool unusable)
    {
        if (unusable)
        {
            return pod.StatusDetail ?? T["PodStatus_Incompatible"].Value;
        }

        var presence = StatusPresentation.IsAbsent(pod.Status)
            ? T["PodStatus_Disconnected"].Value
            : T["PodStatus_Connected"].Value;

        return isCurrent ? $"{presence} · {T["Pairing_CurrentlyPaired"].Value}" : presence;
    }

    private void Select(string? serial)
    {
        _selected = serial;
        _message = null;
    }

    private void Reset()
    {
        _selected = _committed;
        _message = null;
    }

    private async Task SavePairingAsync()
    {
        if (_card is null)
        {
            return;
        }

        _busy = true;
        _message = null;

        // Both directions go through the one coordinator. The reversal here is only which argument is fixed:
        // the card is, and the Pod is the choice.
        var outcome = _selected is { } serial
            ? await Pairing.PairAsync(serial, _card.Id)
            : _committed is { } previous
                ? await Pairing.UnpairAsync(previous)
                : PairOutcome.Ok(null);

        _busy = false;
        _failed = !outcome.Succeeded;

        if (!outcome.Succeeded)
        {
            _message = T["Error_CommandFailed", outcome.Error ?? ""];
            return;
        }

        _committed = _selected;

        if (outcome.StolenFrom is { } stolen && State.FindPod(stolen) is { } stolenPod)
        {
            _message = T["Pairing_Stolen", Display.PodName(stolenPod)];
        }
    }

    private async Task SaveNameAsync()
    {
        if (_card is null)
        {
            return;
        }

        _busy = true;
        try
        {
            await Client.SetAudioNameAsync(_card.Id, _nameField);
            _savedName = _nameField;
        }
        catch (NexusCommandException ex)
        {
            _failed = true;
            _message = T["Error_CommandFailed", ex.ServiceMessage ?? ex.Message];
        }
        finally
        {
            _busy = false;
        }
    }
}
