using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;

namespace Auris.Nexus.Components;

public partial class PageScroll
{
    [Inject] private NavigationManager Nav { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter] public RenderFragment? ChildContent { get; set; }

    private ElementReference _element;
    private string _path = "";

    protected override void OnInitialized()
    {
        _path = PathOf(Nav.Uri);
        Nav.LocationChanged += OnLocationChanged;
    }

    protected override void OnDisposing() => Nav.LocationChanged -= OnLocationChanged;

    // Only a new path is a new page or tab: a change of query or fragment alone keeps the reader where they are.
    private void OnLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        var path = PathOf(e.Location);
        if (path == _path)
        {
            return;
        }

        _path = path;
        _ = InvokeAsync(ScrollToTopAsync);
    }

    private async Task ScrollToTopAsync()
    {
        try
        {
            await JS.InvokeVoidAsync("aurisScroll.toTop", _element);
        }
        catch (JSDisconnectedException)
        {
            // The page is going away with its renderer; there is nothing left to scroll.
        }
    }

    private string PathOf(string uri) => new Uri(Nav.ToAbsoluteUri(uri).GetLeftPart(UriPartial.Path)).AbsolutePath;
}
