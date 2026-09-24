using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;
using Auris.WindowSpike.Shared;
using Microsoft.AspNetCore.Components.WebView;
using Microsoft.AspNetCore.Components.WebView.Wpf;
using Microsoft.Extensions.DependencyInjection;

namespace Auris.WindowSpike.WpfHost;

/// <summary>
/// The candidate host: WPF windows, each with Microsoft's BlazorWebView, all sharing ONE service provider — so the
/// same SharedTicker instance, not a copy handed to a second container. Modes: none = multi-window + settings + chrome;
/// --splash = splash strategies 1 (runtime transparent→opaque) and 2 (separate transparent window).
/// </summary>
public static class Program
{
    private static readonly IServiceProvider Services = BuildServices();

    [STAThread]
    public static void Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Startup += (_, _) =>
        {
            if (args.Contains("--splash"))
            {
                SplashTests();
            }
            else
            {
                MultiWindow(args.Contains("--auto"));
            }
        };
        app.Run();
        Log("application exited");
    }

    private static IServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddWpfBlazorWebView();
        services.AddSingleton<SharedTicker>();
        return services.BuildServiceProvider();
    }

    private static void MultiWindow(bool auto)
    {
        var ticker = Services.GetRequiredService<SharedTicker>();
        var a = new WindowContext { Name = "Window A", Host = "WPF" };
        var windowA = CreatePanelWindow(a, left: 2300, top: 150);
        Application.Current.MainWindow = windowA;

        a.OpenSecondWindow = () =>
        {
            var b = new WindowContext { Name = "Window B", Host = "WPF" };
            var windowB = CreatePanelWindow(b, left: 2860, top: 150);
            b.CloseThisWindow = () => { windowB.Close(); return Task.CompletedTask; };
            windowB.Show();
            Log("window B shown");
            return Task.CompletedTask;
        };

        windowA.Show();

        if (auto)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000);
                Log($"opening B, ticker={ticker.Value}");
                await windowA.Dispatcher.InvokeAsync(() => a.OpenSecondWindow!());
                await Task.Delay(5000);
                Log($"closing B, ticker={ticker.Value}");
                await windowA.Dispatcher.InvokeAsync(() =>
                {
                    foreach (var w in Application.Current.Windows.OfType<Window>().Where(w => w != windowA).ToList())
                    {
                        w.Close();
                    }
                });
                await Task.Delay(3000);
                Log($"A still open={await windowA.Dispatcher.InvokeAsync(() => windowA.IsVisible)}, ticker={ticker.Value}");
            });
        }
    }

    /// <summary>
    /// Custom chrome the WPF way: WindowChrome with no caption, keeping the standard window styles underneath so
    /// Windows 11 still rounds, shadows, resizes and snaps it. The question is whether the see-through top strip appears.
    /// </summary>
    private static Window CreatePanelWindow(WindowContext context, double left, double top)
    {
        var window = new Window
        {
            Title = $"WPF — {context.Name}",
            Width = 520,
            Height = 340,
            Left = left,
            Top = top,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Background = new SolidColorBrush(Color.FromRgb(0x1c, 0x1c, 0x1c)),
        };
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false,
        });

        var webView = new BlazorWebView { HostPage = "wwwroot/index.html", Services = Services };
        webView.RootComponents.Add(new RootComponent
        {
            Selector = "#app",
            ComponentType = typeof(Panel),
            Parameters = new Dictionary<string, object?> { ["Window"] = context },
        });
        webView.BlazorWebViewInitialized += (_, e) => LockDown(e, context.Name);
        window.Content = webView;
        return window;
    }

    /// <summary>The Release lockdown of backlog C3, set directly on WebView2's own settings object.</summary>
    private static void LockDown(BlazorWebViewInitializedEventArgs e, string name)
    {
        var settings = e.WebView.CoreWebView2.Settings;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsStatusBarEnabled = false;
        Log($"{name}: WebView2 settings applied — devtools={settings.AreDevToolsEnabled}, contextmenu={settings.AreDefaultContextMenusEnabled}, " +
            $"accelerators={settings.AreBrowserAcceleratorKeysEnabled}, zoom={settings.IsZoomControlEnabled}, statusbar={settings.IsStatusBarEnabled}");
    }

    private static void SplashTests()
    {
        // Strategy 2: a separate window, transparent at the WPF level, whose page paints only a rounded card.
        var splash = new Window
        {
            Title = "WPF splash (strategy 2)",
            Width = 420,
            Height = 260,
            Left = 2300,
            Top = 160,
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
        };
        splash.Content = SplashView("strategy 2 — separate transparent window");

        // Strategy 1: an ordinary (non-layered) window whose WebView2 background starts transparent and is switched to
        // opaque at runtime — the only switch WebView2 itself offers.
        var switching = new Window
        {
            Title = "WPF strategy 1",
            Width = 420,
            Height = 260,
            Left = 2800,
            Top = 160,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Background = Brushes.Transparent,
        };
        WindowChrome.SetWindowChrome(switching, new WindowChrome { CaptionHeight = 0, GlassFrameThickness = new Thickness(-1), UseAeroCaptionButtons = false });
        var switchingView = SplashView("strategy 1 — runtime switch");
        switching.Content = switchingView;

        Application.Current.MainWindow = splash;
        splash.Show();
        switching.Show();

        _ = Task.Run(async () =>
        {
            await Task.Delay(4000);
            Log("strategy 1: switching WebView2 background to opaque");
            await switching.Dispatcher.InvokeAsync(() =>
            {
                switchingView.WebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 0x1c, 0x1c, 0x1c);
                switching.Background = new SolidColorBrush(Color.FromRgb(0x1c, 0x1c, 0x1c));
            });
            await Task.Delay(4000);
            await splash.Dispatcher.InvokeAsync(() => { switching.Close(); splash.Close(); });
        });
    }

    private static BlazorWebView SplashView(string label)
    {
        var view = new BlazorWebView { HostPage = "wwwroot/index.html", Services = Services };
        view.RootComponents.Add(new RootComponent
        {
            Selector = "#app",
            ComponentType = typeof(Splash),
            Parameters = new Dictionary<string, object?> { ["Label"] = label },
        });
        // WebView2 paints white until the page loads unless its own background is transparent.
        view.Loaded += (_, _) => view.WebView.DefaultBackgroundColor = System.Drawing.Color.Transparent;
        return view;
    }

    private static void Log(string what) => Console.WriteLine($"[spike] {DateTime.Now:HH:mm:ss.fff} {what}");
}
