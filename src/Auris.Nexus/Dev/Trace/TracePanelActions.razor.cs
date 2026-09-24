#if AURIS_DEV_TOOLS
using Auris.Nexus.State;
using Auris.Nexus.Trace;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components.Trace;

public partial class TracePanelActions
{
    [Inject] private TraceController Trace { get; set; } = default!;

    [Inject] private UiState Ui { get; set; } = default!;

    private async Task CloseAsync()
    {
        Ui.TraceDock = TraceDock.Hidden;
        await Trace.StopAsync();
    }
}
#endif
