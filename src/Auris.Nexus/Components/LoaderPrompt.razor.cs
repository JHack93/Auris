using Auris.Contracts.Pipe;
using Auris.Nexus.Firmware;
using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class LoaderPrompt
{
    [Inject] private NexusState State { get; set; } = default!;

    [Inject] private FirmwareUpdateCoordinator Updates { get; set; } = default!;

    private PodInfo? _pod;
    private bool _cancelling;

    protected override void OnInitialized() => Subscribe(h => State.Changed += h, h => State.Changed -= h);

    /// <summary>The first Pod waiting for the user; with two at once, the second is asked for once the first is done.</summary>
    protected override void OnParametersSet()
    {
        _pod = State.Pods
            .Where(p => p.Status == PodStatus.WaitingForLoader)
            .OrderBy(p => p.Serial, StringComparer.Ordinal)
            .FirstOrDefault();
        if (_pod is null)
        {
            _cancelling = false;
        }
    }

    private async Task CancelAsync()
    {
        if (_pod is { } pod)
        {
            _cancelling = true;
            await Updates.CancelAsync(pod.Serial);
        }
    }
}
