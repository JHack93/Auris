#if AURIS_DEV_TOOLS
using Auris.Nexus.Hosting;
using Auris.Nexus.State;
using Auris.Nexus.Trace;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components.Trace;

public partial class TracePanelActions
{
    [Inject] private TraceController Trace { get; set; } = default!;

    [Inject] private UiState Ui { get; set; } = default!;

    [Inject] private TraceWindowHost Window { get; set; } = default!;

    private bool Floating => Ui.TraceDock == TraceDock.Floating;

    private string MaximizeLabel => Window.IsMaximized ? T["Window_Restore"] : T["Window_Maximize"];

    protected override void OnInitialized() =>
        Subscribe(h => Window.StateChanged += h, h => Window.StateChanged -= h);

    private async Task CloseAsync()
    {
        Ui.TraceDock = TraceDock.Hidden;
        await Trace.StopAsync();
    }
}
#endif
