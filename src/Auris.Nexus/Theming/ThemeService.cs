using Auris.Nexus.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace Auris.Nexus.Theming;

/// <summary>
/// src/Auris.Nexus/CLAUDE.md §8.2's three modes. "Match OS" is the default and stays subscribed to
/// <c>prefers-color-scheme</c> for the app's lifetime (root §4.1: subscribed, never polled); an explicit override
/// lives in Nexus's own local settings (§10) and is the only thing that stops the OS preference from applying.
///
/// The resolved theme — always <c>light</c> or <c>dark</c>, never <c>match-os</c> — is written to
/// <c>data-theme</c> on the document root, which is the one attribute the token block in tokens.css keys off.
/// </summary>
public sealed class ThemeService(LocalSettingsStore settings, ILogger<ThemeService> logger) : IDisposable
{
    private IJSRuntime? _js;
    private DotNetObjectReference<ThemeService>? _self;
    private string _osTheme = "light";

    /// <summary>Raised when the rendered theme changes, so the shell can re-render anything that reads it.</summary>
    public event Action? Changed;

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
    /// Attaches to the browser side once, at first render of the shell. The OS theme comes back from the same call
    /// that subscribes to it, so there is no window in which the app is showing a theme nothing has reported yet.
    /// </summary>
    public async Task InitializeAsync(IJSRuntime js)
    {
        if (ReferenceEquals(js, _js))
        {
            // The same page again (a layout re-created by navigation): already subscribed, only repaint.
            await ApplyAsync();
            return;
        }

        // A new page instance — another window (the splash, then the main window), or a reload. A DotNetObjectReference
        // belongs to the JS runtime it was first handed to, so each runtime gets its own; reusing one across runtimes
        // is what once stopped the renderer on F5 (src/Auris.Nexus/CLAUDE.md §8.10).
        _self?.Dispose();
        _js = js;
        _self = DotNetObjectReference.Create(this);
        _osTheme = await js.InvokeAsync<string>("aurisTheme.subscribe", _self);

        Preference = Parse(settings.Get(LocalSettingsCatalog.ThemeKey));
        settings.SettingChanged -= OnSettingChanged;
        settings.SettingChanged += OnSettingChanged;

        await ApplyAsync();
    }

    /// <summary>
    /// Records the user's choice through the local settings store rather than holding it here — the Settings
    /// screen writes the same key through the same generic path (§5.4), so a change from either place lands once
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
            await ApplyAsync();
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
        if (setting.Key != LocalSettingsCatalog.ThemeKey)
        {
            return;
        }

        Preference = Parse(setting.Value);
        _ = ApplyAsync();
    }

    private async Task ApplyAsync()
    {
        if (_js is null)
        {
            return;
        }

        try
        {
            await _js.InvokeVoidAsync("aurisTheme.apply", Resolved);
            Changed?.Invoke();
        }
        catch (JSDisconnectedException)
        {
            // The window is closing; there is nothing left to paint.
        }
    }

    public void Dispose()
    {
        settings.SettingChanged -= OnSettingChanged;
        _self?.Dispose();
    }
}
