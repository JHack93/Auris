using System.Reflection;
using Auris.WindowSpike.Shared;
using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;
using Photino.NET;

namespace Auris.WindowSpike.PhotinoHost;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Contains("--probe"))
        {
            Probe();
            return;
        }

        if (args.Contains("--stress"))
        {
            Stress(args);
            return;
        }

        if (args.Contains("--splash-switch"))
        {
            SplashSwitch(args);
            return;
        }

        if (args.Contains("--corners"))
        {
            Corners(args);
            return;
        }

        MultiWindow(args);
    }

    /// <summary>What .NET can reach: anything about WebView2 settings, transparency, a second window.</summary>
    private static void Probe()
    {
        foreach (var type in new[] { typeof(PhotinoBlazorApp), typeof(PhotinoBlazorAppBuilder), typeof(PhotinoWindow) })
        {
            Console.WriteLine($"=== {type.FullName}");
            foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                         .Where(m => m.MemberType is MemberTypes.Method or MemberTypes.Property or MemberTypes.Field or MemberTypes.Constructor)
                         .Select(m => $"{m.MemberType,-11} {m}")
                         .Where(s => !s.Contains("<"))
                         .Distinct()
                         .Order())
            {
                Console.WriteLine("  " + member);
            }
        }

        // Anything in either assembly that mentions CoreWebView2 would be the managed handle to WebView2's settings.
        var hits = typeof(PhotinoWindow).Assembly.GetTypes().Concat(typeof(PhotinoBlazorApp).Assembly.GetTypes())
            .SelectMany(t => t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .Where(m => m.ToString()!.Contains("WebView2", StringComparison.OrdinalIgnoreCase))
                .Select(m => $"{t.Name}.{m}"))
            .Distinct().ToList();
        Console.WriteLine($"=== members mentioning WebView2: {hits.Count}");
        hits.ForEach(h => Console.WriteLine("  " + h));
    }

    private static void MultiWindow(string[] args)
    {
        var ticker = new SharedTicker();
        var a = new WindowContext { Name = "Window A", Host = "Photino" };
        var appA = Build(args, ticker, a);
        appA.MainWindow.SetTitle("Photino — Window A").SetSize(560, 380).Center();

        a.OpenSecondWindow = () =>
        {
            var b = new WindowContext { Name = "Window B", Host = "Photino" };
            var appB = Build(args, ticker, b);
            b.CloseThisWindow = () => { appB.MainWindow.Close(); return Task.CompletedTask; };
            appB.MainWindow.SetTitle("Photino — Window B").SetSize(560, 380).SetLeft(80).SetTop(80);
            if (args.Contains("--auto"))
            {
                appB.MainWindow.WindowCreated += (_, _) => _ = Task.Run(async () =>
                {
                    Console.WriteLine($"[spike] {DateTime.Now:HH:mm:ss} B created");
                    await Task.Delay(6000);
                    Console.WriteLine($"[spike] {DateTime.Now:HH:mm:ss} closing B, ticker={ticker.Value}");
                    appB.MainWindow.Invoke(() => appB.MainWindow.Close());
                    await Task.Delay(4000);
                    Console.WriteLine($"[spike] {DateTime.Now:HH:mm:ss} closing A, ticker={ticker.Value}");
                    appA.MainWindow.Invoke(() => appA.MainWindow.Close());
                });
            }

            Console.WriteLine("[spike] second PhotinoBlazorApp built; calling Run()");
            // Run() is what the first app uses; whether a second one can run beside it is the question.
            appB.Run();
            Console.WriteLine("[spike] second window's Run() returned");
            return Task.CompletedTask;
        };

        // Scripted run (--auto): open B, close B, close A — so the outcome does not depend on anyone clicking.
        if (args.Contains("--auto"))
        {
            appA.MainWindow.WindowCreated += (_, _) => _ = Task.Run(async () =>
            {
                await Task.Delay(2000);
                Console.WriteLine($"[spike] {DateTime.Now:HH:mm:ss} opening B, ticker={ticker.Value}");
                appA.MainWindow.Invoke(() => a.OpenSecondWindow!());
            });
        }

        appA.Run();
        Console.WriteLine($"[spike] {DateTime.Now:HH:mm:ss} first window closed, ticker={ticker.Value}");
    }

    /// <summary>
    /// The undock/re-dock cycle, repeated: open B, close B, five times, checking A still renders after each; then B
    /// open while A — the main window — closes. Every step logs the shared ticker and how many renders each window got.
    /// </summary>
    private static void Stress(string[] args)
    {
        var ticker = new SharedTicker();
        var rendersA = 0;
        var rendersB = 0;
        var a = new WindowContext { Name = "Window A", Host = "Photino" };
        var appA = Build(args, ticker, a);
        appA.MainWindow.SetTitle("Photino — A (stress)").SetSize(520, 340).SetLeft(2300).SetTop(150);
        appA.MainWindow.WebMessageReceived += (_, _) => { };
        ticker.Changed += () => Interlocked.Increment(ref rendersA);

        PhotinoBlazorApp? appB = null;
        void Log(string what) => Console.WriteLine($"[spike] {DateTime.Now:HH:mm:ss.fff} {what} ticker={ticker.Value}");

        appA.MainWindow.WindowCreated += (_, _) => _ = Task.Run(async () =>
        {
            await Task.Delay(1500);
            for (var cycle = 1; cycle <= 5; cycle++)
            {
                var opened = new TaskCompletionSource();
                appA.MainWindow.Invoke(() =>
                {
                    var b = new WindowContext { Name = $"Window B #{cycle}", Host = "Photino" };
                    appB = Build(args, ticker, b);
                    appB.MainWindow.SetTitle($"Photino — B #{cycle}").SetSize(520, 340).SetLeft(2860).SetTop(150);
                    appB.MainWindow.WindowCreated += (_, _) => opened.TrySetResult();
                    appB.Run();
                });
                await opened.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Log($"cycle {cycle}: B open");
                await Task.Delay(1200);
                appA.MainWindow.Invoke(() => appB!.MainWindow.Close());
                await Task.Delay(600);
                Log($"cycle {cycle}: B closed, A alive={!appA.MainWindow.WindowHandle.Equals(IntPtr.Zero)}");
            }

            // Final case: B open, then the main window closes first.
            var last = new TaskCompletionSource();
            appA.MainWindow.Invoke(() =>
            {
                appB = Build(args, ticker, new WindowContext { Name = "Window B (last)", Host = "Photino" });
                appB.MainWindow.SetTitle("Photino — B (last)").SetSize(520, 340).SetLeft(2860).SetTop(150);
                appB.MainWindow.WindowCreated += (_, _) => last.TrySetResult();
                appB.Run();
            });
            await last.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Log("last B open; closing A first");
            await Task.Delay(1500);
            appA.MainWindow.Invoke(() => appA.MainWindow.Close());
        });

        appA.Run();
        Log("A's Run() returned (main window closed) — process now exiting");
    }

    /// <summary>
    /// Splash strategy 1: the same window, transparent and chromeless at splash size, then switched to opaque and grown
    /// into a main window — the way Nexus's one window plays both parts today. Screenshots are taken from outside.
    /// </summary>
    private static void SplashSwitch(string[] args)
    {
        var app = BuildSplash(args, "strategy 1 — transparent, same window");
        app.MainWindow.SetTitle("Splash strategy 1").SetChromeless(true).SetTransparent(true).SetResizable(false)
            .SetSize(420, 260).SetLeft(2400).SetTop(200);

        app.MainWindow.WindowCreated += (_, _) => _ = Task.Run(async () =>
        {
            Console.WriteLine($"[spike] {DateTime.Now:HH:mm:ss.fff} splash shown");
            await Task.Delay(4000);
            app.MainWindow.Invoke(() =>
            {
                // Photino refuses SetTransparent after creation on Windows ("can only be set before the native window is
                // instantiated"), so the switch itself is impossible here. What remains to see is how a transparent
                // window looks once grown into a main window — the state Nexus would be stuck in.
                app.MainWindow.SetResizable(true).SetSize(800, 520).SetLeft(2300).SetTop(150);
            });
            Console.WriteLine($"[spike] {DateTime.Now:HH:mm:ss.fff} switched to opaque + main size");
            await Task.Delay(4000);
            app.MainWindow.Invoke(() => app.MainWindow.Close());
        });

        app.Run();
    }

    /// <summary>
    /// Splash strategy 3, and the see-through strip: three chromeless windows side by side — non-resizable without and
    /// with DWMWA_WINDOW_CORNER_PREFERENCE = ROUND, and a resizable one (the main window's shape) to look for the strip.
    /// </summary>
    private static void Corners(string[] args)
    {
        var plain = BuildPanel(args, "no corner request");
        plain.MainWindow.SetTitle("Corners: plain").SetChromeless(true).SetResizable(false).SetSize(380, 240).SetLeft(2150).SetTop(160);

        plain.MainWindow.WindowCreated += (_, _) => plain.MainWindow.Invoke(() =>
        {
            var rounded = BuildPanel(args, "DWM corner = ROUND");
            rounded.MainWindow.SetTitle("Corners: rounded").SetChromeless(true).SetResizable(false).SetSize(380, 240).SetLeft(2560).SetTop(160);
            rounded.MainWindow.WindowCreated += (_, _) =>
            {
                var hr = Dwm.RoundCorners(rounded.MainWindow.WindowHandle);
                Console.WriteLine($"[spike] DwmSetWindowAttribute(corner=ROUND) -> 0x{hr:X8}");
            };
            rounded.Run();

            var resizable = BuildPanel(args, "resizable chromeless (main window shape)");
            resizable.MainWindow.SetTitle("Corners: resizable").SetChromeless(true).SetResizable(true).SetSize(380, 240).SetLeft(2970).SetTop(160);
            resizable.Run();
        });

        plain.MainWindow.WindowCreated += (_, _) => _ = Task.Run(async () =>
        {
            await Task.Delay(9000);
            plain.MainWindow.Invoke(() => plain.MainWindow.Close());
        });

        plain.Run();
    }

    private static PhotinoBlazorApp BuildSplash(string[] args, string label)
    {
        var builder = PhotinoBlazorAppBuilder.CreateDefault(args);
        builder.Services.AddSingleton(new WindowContext { Name = label, Host = "Photino" });
        builder.RootComponents.Add<Splash>("#app");
        return builder.Build();
    }

    private static PhotinoBlazorApp BuildPanel(string[] args, string label) =>
        Build(args, new SharedTicker(), new WindowContext { Name = label, Host = "Photino" });

    private static PhotinoBlazorApp Build(string[] args, SharedTicker ticker, WindowContext context)
    {
        var builder = PhotinoBlazorAppBuilder.CreateDefault(args);
        builder.Services.AddSingleton(ticker);
        builder.Services.AddSingleton(context);
        builder.RootComponents.Add<Panel>("#app");
        return builder.Build();
    }
}
