using System.Windows;
using System.Windows.Media;

namespace Auris.Nexus.Hosting;

/// <summary>
/// docs/nexus/03-lifecycle.md §3.3's startup window — a window of its own, as that section always described it, now that the host can have more
/// than one. Transparent at the window level with a transparent WebView2 background, so the page's rounded card is the
/// only thing painted: no frame, no square corners, nothing to move or resize. It runs the startup sequence
/// (Pages/Splash.razor) and closes when the main window opens.
/// </summary>
public sealed class SplashWindow : Window
{
    public SplashWindow(IServiceProvider services)
    {
        Title = "Auris Nexus";
        Width = NexusWindow.SplashWidth;
        Height = NexusWindow.SplashHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;

        Content = NexusWebView.Create(services, typeof(Pages.Splash), transparent: true);
    }
}
