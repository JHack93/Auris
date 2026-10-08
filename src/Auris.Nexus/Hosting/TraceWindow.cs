#if AURIS_DEV_TOOLS
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;

namespace Auris.Nexus.Hosting;

/// <summary>
/// docs/nexus/07-release-variants.md §7.3's undocked trace terminal: a real OS window of its own, not a panel floating inside the main one. It is a
/// view and nothing more — it hosts the same TraceTerminalPanel over the same service provider, so the subscription,
/// the history and the pipe connection all stay where they were (Trace/TraceController.cs); closing this window
/// loses none of them. Owned by the main window, so it stays above it, minimises with it and closes with it.
/// Chrome as the main window's (docs/nexus/03-lifecycle.md §3.5): no caption, standard styles underneath, the panel's header is the drag region.
/// </summary>
public sealed class TraceWindow : Window
{
    public const int DefaultWidth = 560;
    public const int DefaultHeight = 380;
    public const int MinimumWidth = 360;
    public const int MinimumHeight = 220;

    public TraceWindow(IServiceProvider services, Window owner, WindowBounds? saved)
    {
        Title = "Auris Nexus — Trace";
        Owner = owner;
        ShowInTaskbar = false;
        var theme = (Theming.ThemeService)services.GetService(typeof(Theming.ThemeService))!;
        var defaultSize = NexusWindow.Scaled(DefaultWidth, DefaultHeight, theme.Scale);
        Width = defaultSize.Width;
        Height = defaultSize.Height;
        Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));

        // Where it was last left (docs/nexus/07-release-variants.md §7.3). The first time, and whenever that place is on no connected monitor any more,
        // it opens on the monitor the main window is on, in the main window's bottom-right corner where the eye
        // already is — kept inside that monitor's work area, and shrunk if the monitor is smaller than the window.
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (saved is { } bounds && bounds.Width >= Math.Round(MinimumWidth * Theming.UiScale.Smallest)
            && bounds.Height >= Math.Round(MinimumHeight * Theming.UiScale.Smallest) && Displays.IsOnAMonitor(bounds))
        {
            Left = bounds.X;
            Top = bounds.Y;
            Width = bounds.Width;
            Height = bounds.Height;
        }
        else
        {
            var area = Displays.WorkAreaOf(owner);
            Width = Math.Min(defaultSize.Width, area.Width);
            Height = Math.Min(defaultSize.Height, area.Height);
            Left = Math.Clamp(owner.Left + owner.ActualWidth - Width - 40, area.Left, area.Right - Width);
            Top = Math.Clamp(owner.Top + owner.ActualHeight - Height - 40, area.Top, area.Bottom - Height);
        }

        WindowFrame.Apply(this, theme);
        NexusWindow.KeepMinimum(this, theme, MinimumWidth, MinimumHeight);

        Content = NexusWebView.Create(services, typeof(Components.Trace.TraceWindowRoot));
    }

    /// <summary>Where it is now, read while it still exists (from <c>Closing</c>): its restored bounds if minimised.</summary>
    public WindowBounds CurrentBounds()
    {
        var rect = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        return new WindowBounds((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
    }
}
#endif
