using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;

namespace Auris.Nexus.Hosting;

/// <summary>
/// The main window (src/Auris.Nexus/CLAUDE.md §3.5): the caption is gone and the titlebar is the app's own
/// (Components/TitleBar.razor), but the window keeps its standard styles underneath via <see cref="WindowChrome"/> —
/// so Windows 11 still draws its rounded corners, border and shadow, resizes it from every edge, snaps it and
/// maximises it into the work area. The Razor app fills it through one BlazorWebView.
/// </summary>
public sealed class MainWindow : Window
{
    public MainWindow(IServiceProvider services)
    {
        Title = "Auris Nexus";
        MinWidth = NexusWindow.MinWidth;
        MinHeight = NexusWindow.MinHeight;
        // Neutral, and only ever seen for the instant before the page paints its own background.
        Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, // the drag region is the Razor titlebar's, not a band of non-client area
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false,
        });

        Content = NexusWebView.Create(services, typeof(App), startPath: "/dashboard");

        // A maximised window with custom chrome is sized past the work area by its resize border on every side; padding
        // the content by the same amount keeps the titlebar and the page's edges on screen.
        StateChanged += (_, _) => Padding = WindowState == WindowState.Maximized
            ? SystemParameters.WindowResizeBorderThickness
            : new Thickness(0);
    }
}
