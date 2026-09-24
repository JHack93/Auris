using Auris.Nexus.Hosting;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class RestartBanner
{
    private bool _busy;
    private string? _error;

    [Inject] private RestartCoordinator Restart { get; set; } = default!;

    protected override void OnInitialized() =>
        Subscribe(h => Restart.Changed += h, h => Restart.Changed -= h);

    private async Task RestartAsync()
    {
        _busy = true;
        _error = null;
        _error = await Restart.RestartNowAsync();
        _busy = false;
    }
}
