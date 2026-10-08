using Auris.Nexus.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace Auris.Nexus.Theming;

/// <summary>
/// docs/nexus/08-theming.md §8.2's three modes. "Match OS" is the default and stays subscribed to
/// <c>prefers-color-scheme</c> for the app's lifetime (root CLAUDE.md §4.1: subscribed, never polled); an explicit override
/// lives in Nexus's own local settings (docs/nexus/10-settings-logs.md §10) and is the only thing that stops the OS preference from applying.
///
/// The resolved theme — always <c>light</c> or <c>dark</c>, never <c>match-os</c> — is written to
/// <c>data-theme</c> on the document root, which is the one attribute the token block in tokens.css keys off.
///
/// The UI size travels with it (docs/nexus/08-theming.md §8.10): the same pages, the same moment, the same call, as
/// <c>--ui-scale</c> on the root. The windows follow it through <see cref="ScaleChanged"/>.
/// </summary>
public sealed class ThemeService(LocalSettingsStore settings, ILogger<ThemeService> logger) : IDisposable
{
    // Every page currently showing Nexus — the splash, the main window, the undocked trace window — each with the
    // reference its own JS runtime was handed. Touched only from the UI thread, where every renderer runs (docs/nexus/02-stack.md §2).
    private readonly Dictionary<IJSRuntime, DotNetObjectReference<ThemeService>> _pages = new(ReferenceEqualityComparer.Instance);
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(2);
    private string _osTheme = "light";
    private bool _settingsAttached;

    /// <summary>Raised when the rendered theme changes, so the shell can re-render anything that reads it.</summary>
    public event Action? Changed;

    /// <summary>Raised when the UI size changes, so a window can resize what it sets in code; not necessarily on the UI thread.</summary>
    public event Action? ScaleChanged;

    /// <summary>The UI size in use, as a factor of the default (<see cref="UiScale"/>).</summary>
    public double Scale => UiScale.Current(settings);

    /// <summary>The user's choice, which may be <see cref="NexusTheme.MatchOs"/> — not necessarily what is drawn.</summary>
    public NexusTheme Preference { get; private set; } = NexusTheme.MatchOs;

    /// <summary>What is actually on screen: the preference with <see cref="NexusTheme.MatchOs"/> already resolved.</summary>
    public string Resolved => Preference switch
    {
        NexusTheme.Light => "light",
        NexusTheme.Dark => "dark",
        _ => _osTheme,
    };

    /// <summary>
    /// Attaches a page to the theme, once per JS runtime, at its first render. The OS theme comes back from the same
    /// call that subscribes to it, so there is no moment in which a page shows a theme nothing has reported yet.
    /// Several pages can be attached at once, one per window, and a change repaints all of them.
    /// </summary>
    public async Task InitializeAsync(IJSRuntime js)
    {
        if (_pages.ContainsKey(js))
        {
            // The same page again (a layout re-created by navigation): already subscribed, only repaint.
            await ApplyAsync(js);
            return;
        }

        // A new page instance — another window, or a reload of one. A DotNetObjectReference belongs to the JS runtime
        // it was first handed to, so each runtime gets its own; reusing one across runtimes is what once stopped the
        // renderer on F5 (docs/nexus/08-theming.md §8.10).
        var self = DotNetObjectReference.Create(this);
        _pages[js] = self;
        _osTheme = await js.InvokeAsync<string>("aurisTheme.subscribe", self);

        // Re-read for every new page. The splash attaches before the store has loaded, so it reads the file itself:
        // the store's defaults would show Match OS to a user who chose Light.
        Preference = Parse(settings.IsLoaded
            ? settings.Get(LocalSettingsCatalog.ThemeKey)
            : LocalSettingsStore.Peek(settings.FilePath, LocalSettingsCatalog.ThemeKey));
        if (!_settingsAttached)
        {
            settings.SettingChanged += OnSettingChanged;
            _settingsAttached = true;
        }

        await ApplyAsync(js);
        Changed?.Invoke();
    }

    /// <summary>
    /// Records the user's choice through the local settings store rather than holding it here — the Settings
    /// screen writes the same key through the same generic path (docs/nexus/05-screens.md §5.4), so a change from either place lands once
    /// and is picked up by <see cref="OnSettingChanged"/>.
    /// </summary>
    public Task SetPreferenceAsync(NexusTheme theme, CancellationToken cancellationToken = default) =>
        settings.SetAsync(LocalSettingsCatalog.ThemeKey, Serialize(theme), cancellationToken);

    [JSInvokable]
    public async Task OnOsThemeChanged(string theme)
    {
        _osTheme = theme;
        logger.LogDebug("Windows switched to the {Theme} theme", theme);

        // Only worth a repaint while we are actually following the OS; an explicit override ignores this entirely.
        if (Preference == NexusTheme.MatchOs)
        {
            await ApplyAllAsync();
        }
    }

    public static NexusTheme Parse(string? value) => value switch
    {
        "light" => NexusTheme.Light,
        "dark" => NexusTheme.Dark,
        _ => NexusTheme.MatchOs,
    };

    public static string Serialize(NexusTheme theme) => theme switch
    {
        NexusTheme.Light => "light",
        NexusTheme.Dark => "dark",
        _ => "match-os",
    };

    private void OnSettingChanged(Contracts.Pipe.SettingInfo setting)
    {
        if (setting.Key == LocalSettingsCatalog.ThemeKey)
        {
            Preference = Parse(setting.Value);
            _ = ApplyAllAsync();
        }
        else if (setting.Key == LocalSettingsCatalog.UiSizeKey)
        {
            _ = ApplyAllAsync();
            ScaleChanged?.Invoke();
        }
    }

    /// <summary>
    /// Every attached page at once, so one that no longer answers cannot hold up the others. A window that has closed
    /// does not always say so: the splash's runtime, called after its window was gone, neither threw nor returned, and
    /// every window listed after it stopped repainting. A page gets <see cref="PageTimeout"/> to answer, then is dropped.
    /// </summary>
    private async Task ApplyAllAsync()
    {
        await Task.WhenAll(_pages.Keys.ToList().Select(ApplyAsync));
        Changed?.Invoke();
    }

    private async Task ApplyAsync(IJSRuntime js)
    {
        try
        {
            await js.InvokeVoidAsync("aurisTheme.apply", PageTimeout, Resolved, UiScale.ToCss(Scale));
        }
        catch (Exception ex) when (ex is JSDisconnectedException or ObjectDisposedException or OperationCanceledException)
        {
            // That window has closed or reloaded: nothing left to paint, and it is not asked again.
            logger.LogDebug(ex, "Theme not applied to a page that has gone");
            if (_pages.Remove(js, out var self))
            {
                self.Dispose();
            }
        }
    }

    public void Dispose()
    {
        settings.SettingChanged -= OnSettingChanged;
        foreach (var self in _pages.Values)
        {
            self.Dispose();
        }

        _pages.Clear();
    }
}
