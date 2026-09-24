using Auris.Contracts.Pipe;
using Auris.Nexus.Components;
using Auris.Nexus.Pairing;
using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Pages.CardTabs;

public partial class CardPairingTab
{
    [Parameter, EditorRequired] public AudioInfo Card { get; set; } = default!;

    private IReadOnlyList<PodInfo> _pods = [];
    private string? _selected;
    private string? _committed;
    private string? _message;
    private bool _failed;
    private bool _busy;

    private bool _dirty => _selected != _committed;

    private string? Owner => Card.PairedSerials.FirstOrDefault();

    protected override void OnInitialized() =>
        Subscribe(h => State.Changed += h, h => State.Changed -= h);

    protected override void OnParametersSet()
    {
        // Connected first, then by name; incompatible Pods left out unless one is this card's current pairing.
        _pods = [.. State.Pods
            .Where(p => p.Status != PodStatus.Incompatible || IsCurrent(p))
            .OrderBy(p => StatusPresentation.IsAbsent(p.Status))
            .ThenBy(Display.PodName, StringComparer.CurrentCultureIgnoreCase)];

        // Re-seed from Service only while the user has no unsaved choice: pushed events arrive constantly and must
        // not undo an in-progress decision (the Pod's Pairing tab follows the same rule).
        if (!_dirty)
        {
            _selected = Owner;
        }

        _committed = Owner;
    }

    private bool IsCurrent(PodInfo pod) => Owner is { } owner && owner.Equals(pod.Serial, StringComparison.OrdinalIgnoreCase);

    private string PodSub(PodInfo pod, bool isCurrent)
    {
        // Only the current pairing can be incompatible here; say why rather than just "connected".
        if (pod.Status == PodStatus.Incompatible)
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

    private async Task SaveAsync()
    {
        _busy = true;
        _message = null;

        // Both directions go through the one coordinator. The reversal here is only which argument is fixed: the
        // card is, and the Pod is the choice.
        var outcome = _selected is { } serial
            ? await Pairing.PairAsync(serial, Card.Id)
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
}
