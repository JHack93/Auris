using Microsoft.AspNetCore.Components.WebView;
using Microsoft.AspNetCore.Components.WebView.Wpf;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Builds the BlazorWebView every Nexus window hosts (src/Auris.Nexus/CLAUDE.md §2, §3.5). All of them share the one
/// application service provider, so a second window is a second view over the same client, state and trace buffer —
/// never a second copy of them. Each gets the same WebView2 policy the moment WebView2 exists.
/// </summary>
public static class NexusWebView
{
    public const string HostPage = "wwwroot/index.html";

    private const string LockMouseNavigationScript = """
        ['mousedown', 'mouseup', 'auxclick'].forEach(type => window.addEventListener(type, e => {
            if (e.button === 3 || e.button === 4) { e.preventDefault(); e.stopPropagation(); }
        }, true));
        """;

#if AURIS_DEV_TOOLS
    /// <summary>
    /// Extra Chromium switches for every Nexus WebView (`--devtools-port`, Program.cs). Passed through the environment
    /// options rather than <c>WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS</c>: the BlazorWebView builds its own options, and
    /// with them in place the variable was never applied. Every window shares one environment, so each gets the same.
    /// </summary>
    public static string? AdditionalBrowserArguments { get; set; }
#endif

    public static BlazorWebView Create(IServiceProvider services, Type rootComponent, string? startPath = null, bool transparent = false)
    {
        var view = new BlazorWebView { HostPage = HostPage, Services = services };
        if (startPath is not null)
        {
            view.StartPath = startPath;
        }

        view.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = rootComponent });

        // Nexus's own category: the framework's (Microsoft.*) is filtered to warnings and above in the log (§10).
        var logger = (services.GetService(typeof(ILoggerFactory)) as ILoggerFactory)?.CreateLogger(typeof(NexusWebView).FullName!);
        view.BlazorWebViewInitialized += (_, e) => ApplyPolicy(e.WebView.CoreWebView2, logger);

        view.BlazorWebViewInitializing += (_, e) =>
        {
            // WebView2's profile beside the rest of this build's files (§3.6, §10); its default, named after the exe,
            // would be shared by a Debug and an installed Nexus and left behind by uninstall.
            e.UserDataFolder = Path.Combine(BuildIdentity.LocalFolder, "WebView2");
#if AURIS_DEV_TOOLS
            if (AdditionalBrowserArguments is { } arguments)
            {
                e.EnvironmentOptions ??= new CoreWebView2EnvironmentOptions();
                e.EnvironmentOptions.AdditionalBrowserArguments = arguments;
            }
#endif
        };

        if (transparent)
        {
            // WebView2 paints its own background until the page has loaded; transparent here is what lets a window
            // that paints only a rounded card (the splash) be see-through everywhere else.
            view.Loaded += (_, _) => view.WebView.DefaultBackgroundColor = System.Drawing.Color.Transparent;
        }

        return view;
    }

    /// <summary>
    /// §3.5: a normal release is an app, not a browser. Developer tools, the browser context menu, browser shortcuts
    /// (F5/Ctrl+R reload, Ctrl+F find, Ctrl+P print, Alt+←/→ history), zoom (Ctrl+wheel, Ctrl+±/0, pinch), swipe
    /// navigation and the link status bar are all off. A build carrying the developer surface (Debug, Dev-Release —
    /// <c>AURIS_DEV_TOOLS</c>) keeps every one of them. Editing shortcuts inside fields (copy, paste, undo, select all)
    /// are not browser accelerators and keep working either way.
    ///
    /// Set on WebView2's own settings object, which the previous host could not reach at all — the reason its
    /// "devtools off" switch never took effect and none of the rest could be switched off.
    /// </summary>
    private static void ApplyPolicy(CoreWebView2 webView, ILogger? logger)
    {
        // A real page load — the first one, or a reload. In-app navigation between Blazor routes is not one, so after
        // startup this line appearing again means the page was reloaded (F5, or WebView2 restarting its renderer).
        webView.NavigationStarting += (_, e) => logger?.LogInformation("WebView page load: {Uri}", e.Uri);

        // The page's language is the UI language (§9), not index.html's static one — for screen readers and anything
        // else that reads it. Set on every document before it renders.
        var language = System.Globalization.CultureInfo.CurrentUICulture.Name is { Length: > 0 } name ? name : "en";
        _ = webView.AddScriptToExecuteOnDocumentCreatedAsync(
            $"document.addEventListener('DOMContentLoaded', () => document.documentElement.lang = '{language}');");

        var settings = webView.Settings;
#if AURIS_DEV_TOOLS
        settings.AreDevToolsEnabled = true;
        settings.AreDefaultContextMenusEnabled = true;
        logger?.LogDebug("WebView2 policy: developer build, browser behaviour left on");
#else
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsStatusBarEnabled = false;

        // The mouse's back/forward buttons (3 and 4) are not accelerator keys: swallowed in every document, before any
        // page script runs, so they never reach the history.
        _ = webView.AddScriptToExecuteOnDocumentCreatedAsync(LockMouseNavigationScript);
        logger?.LogDebug("WebView2 policy: normal release, browser behaviour locked down");
#endif
    }
}
