using Microsoft.JSInterop;

namespace Auris.Nexus.Hosting;

/// <summary>
/// The one object JavaScript is allowed to call back into for window movement (§3.5). It exists as its own type
/// rather than as a <c>[JSInvokable]</c> on a Razor component because the drag must survive navigation: the
/// pointer handlers in nexus.js are attached to the window for the app's lifetime, and a reference to a component
/// that has since been disposed would fail mid-drag.
/// </summary>
public sealed class WindowDragBridge(NexusWindow window) : IDisposable
{
    private DotNetObjectReference<WindowDragBridge>? _self;

    public async Task AttachAsync(IJSRuntime js)
    {
        _self ??= DotNetObjectReference.Create(this);
        await js.InvokeVoidAsync("aurisWindow.registerHost", _self);
    }

    [JSInvokable]
    public void MoveWindowBy(int dx, int dy) => window.MoveBy(dx, dy);

    public void Dispose() => _self?.Dispose();
}
