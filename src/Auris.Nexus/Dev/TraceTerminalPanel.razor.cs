#if AURIS_DEV_TOOLS
using Auris.Contracts.Pipe;
using Auris.Nexus.Hosting;
using Auris.Nexus.State;
using Auris.Nexus.Trace;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Auris.Nexus.Components.Trace;

public partial class TraceTerminalPanel
{
    [Inject] private TraceController Trace { get; set; } = default!;

    [Inject] private NexusState State { get; set; } = default!;

    [Inject] private UiState Ui { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Inject] private TraceWindowHost TraceWindow { get; set; } = default!;

    [Parameter, EditorRequired] public TraceDock Position { get; set; }

    private ElementReference _terminal;
    private ElementReference _panel;
    private ElementReference _handle;
    private DotNetObjectReference<TraceTerminalPanel>? _self;
    private IReadOnlyList<TraceEntry> _entries = [];
    private bool _followTail = true;

    private bool Narrow => Position is TraceDock.Right or TraceDock.Floating;

    private string PositionClass => Position switch
    {
        TraceDock.Right => "right",
        TraceDock.Floating => "floating",
        _ => "bottom",
    };

    /// <summary>The handle's drag ended (or it was double-clicked): the size to render and remember.</summary>
    [JSInvokable]
    public void OnResized(int size)
    {
        if (Position == TraceDock.Bottom)
        {
            Ui.TraceBottomSize = size;
        }
        else if (Position == TraceDock.Right)
        {
            Ui.TraceRightSize = size;
        }
    }

    protected override async Task OnInitializedAsync()
    {
        Subscribe(h => Trace.Log.Changed += h, h => Trace.Log.Changed -= h);
        Subscribe(h => Trace.Changed += h, h => Trace.Changed -= h);
        Subscribe(h => State.Changed += h, h => State.Changed -= h);
        Subscribe(h => Ui.Changed += h, h => Ui.Changed -= h);

        // Opening the panel arms the subscription at the default level, so it starts producing immediately
        // rather than showing an empty terminal until the user finds the level control.
        if (Trace.Subscription is null)
        {
            await Trace.SubscribeAsync(Trace.Serial, TraceLevel.Semantic);
        }
    }

    protected override void OnParametersSet() => _entries = Trace.Log.Entries;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (Position is TraceDock.Bottom or TraceDock.Right)
        {
            // Every render: the handle is a different element after a move between bottom and right; attaching the
            // same one again only refreshes its reference and size (nexus.js). The size is the one this docked position
            // was last left at (UiState), in CSS pixels, deliberately not rem: it is what the user dragged the panel to
            // on screen, so it comes back exactly as left whatever the root size is. nexus.js sets it on the panel, never
            // the markup; the stylesheet still bounds it, so a size saved on a larger window never swallows a smaller one.
            _self ??= DotNetObjectReference.Create(this);
            var bottom = Position == TraceDock.Bottom;
            await JS.InvokeVoidAsync("aurisDock.attach", _handle, _panel, bottom ? "horizontal" : "vertical", _self,
                bottom ? 120 : 260, bottom ? UiState.DefaultTraceBottomSize : UiState.DefaultTraceRightSize,
                bottom ? Ui.TraceBottomSize : Ui.TraceRightSize);
        }

        // Follow the tail only while the reader is already at the bottom: scrolling up to look at something must
        // not be yanked back by the next frame that lands, and at frames level they land constantly.
        if (_followTail)
        {
            await JS.InvokeVoidAsync("aurisScroll.toBottom", _terminal);
        }

        _followTail = await JS.InvokeAsync<bool>("aurisScroll.isAtBottom", _terminal);
    }

    /// <summary>
    /// Undocked, the grip is the window's caption: the first press drags, the second maximises or restores. Counted on
    /// mousedown, as the main titlebar's press is (TitleBar.razor.cs says why not pointerdown or dblclick).
    /// </summary>
    private void OnGripPress(MouseEventArgs e)
    {
        if (Position != TraceDock.Floating || e.Button != 0)
        {
            return;
        }

        if (e.Detail == 1)
        {
            TraceWindow.BeginDrag();
        }
        else if (e.Detail == 2)
        {
            TraceWindow.ToggleMaximize();
        }
    }

    protected override void OnDisposing() => _self?.Dispose();
}
#endif
