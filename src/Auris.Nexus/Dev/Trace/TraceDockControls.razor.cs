#if AURIS_DEV_TOOLS
using Auris.Nexus.Components.Icons;
using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components.Trace;

public partial class TraceDockControls
{
    private static readonly DockOption[] Options =
    [
        new(TraceDock.Bottom, IconName.DockBottom, "Trace_DockBottom"),
        new(TraceDock.Right, IconName.DockRight, "Trace_DockRight"),
        new(TraceDock.Floating, IconName.DockWindow, "Trace_DockWindow"),
    ];

    [Inject] private UiState Ui { get; set; } = default!;

    /// <summary>Where this panel is now — the option shown as chosen.</summary>
    [Parameter, EditorRequired] public TraceDock Position { get; set; }

    protected override void OnInitialized() => Subscribe(h => Ui.Changed += h, h => Ui.Changed -= h);

    private readonly record struct DockOption(TraceDock Dock, IconName Icon, string LabelKey);
}
#endif
