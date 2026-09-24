#if AURIS_DEV_TOOLS
using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components.Trace;

public partial class TraceDockControls
{
    [Inject] private UiState Ui { get; set; } = default!;

    [Parameter, EditorRequired] public TraceDock Position { get; set; }

    /// <summary>The highlighted position: where the panel is while docked, where it will land while floating.</summary>
    private TraceDock DockTarget => Position == TraceDock.Floating ? Ui.TraceDockPreference : Position;

    protected override void OnInitialized() => Subscribe(h => Ui.Changed += h, h => Ui.Changed -= h);

    /// <summary>
    /// Docked, a position button moves the panel. Floating, it only chooses where the next Dock lands (§7.3) —
    /// it used to dock on the spot, and the Dock button then always went to the bottom whatever had been picked.
    /// </summary>
    private void ChoosePosition(TraceDock position)
    {
        if (Position == TraceDock.Floating)
        {
            Ui.TraceDockPreference = position;
        }
        else
        {
            Ui.TraceDock = position;
        }
    }
}
#endif
