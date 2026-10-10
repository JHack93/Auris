using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;

namespace Auris.Nexus.Hosting;

/// <summary>
/// The main window (docs/nexus/03-lifecycle.md §3.5): the caption is gone and the titlebar is the app's own
/// (Components/TitleBar.razor), but the window keeps its standard styles underneath via <see cref="WindowChrome"/> —
/// so Windows 11 still draws its rounded corners, border and shadow, resizes it from every edge, snaps it and
/// maximises it into the work area. The Razor app fills it through one BlazorWebView.
/// </summary>
public sealed class MainWindow : Window
{
    public MainWindow(IServiceProvider services)
    {
        Title = "Auris Nexus";
        // Neutral, and only ever seen for the instant before the page paints its own background.
        Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));

        var theme = (Theming.ThemeService)services.GetService(typeof(Theming.ThemeService))!;
        WindowFrame.Apply(this, theme);
        NexusWindow.KeepMinimum(this, theme, NexusWindow.MinWidth, NexusWindow.MinHeight);

        var view = NexusWebView.Create(services, typeof(App), startPath: "/dashboard");
        PointerAwayWatcher.Attach(this, view);
        Content = view;

        // A maximised window with custom chrome is sized past the work area by its frame on every side; padding the
        // content by exactly that overhang keeps the titlebar and the page's edges on screen, the titlebar centred.
        // Measured on SizeChanged too: StateChanged arrives while the window still has its previous size. A margin on
        // the view, not Window.Padding, which the default Window template never applies.
        void Fit() => view.Margin = WindowState == WindowState.Maximized ? Displays.MaximisedOverhang(this) : new Thickness(0);
        StateChanged += (_, _) => Fit();
        SizeChanged += (_, _) => Fit();
    }
}
