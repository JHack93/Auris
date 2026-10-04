using System.Globalization;
using System.Text.Json;
using Auris.Nexus.Resources;

namespace Auris.Nexus.Settings;

/// <summary>
/// The UI language (docs/nexus/09-localization.md §9): which languages are installed, and which one this run uses.
///
/// Installed means "a usable language pack is on disk" (<see cref="LanguagePack"/>): English is built in, every other
/// language is a <c>Packages\Languages\&lt;culture&gt;\</c> folder next to the executable whose pack matches this build's
/// <see cref="StringContract"/>. That is what Auris Setup installs (docs/setup/10.1-language-packs.md §10.1), so a new pack
/// appears in the list with no change here.
///
/// The choice is first applied on the main thread before any window exists; a change after that is applied live by
/// <see cref="UiLanguageService"/>.
/// </summary>
public static class UiLanguage
{
    /// <summary>The stored value that means "follow Windows' display language".</summary>
    public const string MatchWindows = "auto";

    /// <summary>The neutral resources' language — always installed, and the fallback for anything unsupported.</summary>
    public static CultureInfo Fallback { get; } = CultureInfo.GetCultureInfo("en");

    /// <summary>Windows' display language, as it was before <see cref="ApplyAtStartup"/> replaced it — what "System" follows.</summary>
    public static CultureInfo Windows { get; private set; } = CultureInfo.CurrentUICulture;

    /// <summary>English first, then every usable pack under <paramref name="languagesDirectory"/>, by name.</summary>
    public static IReadOnlyList<CultureInfo> Installed(string languagesDirectory)
    {
        var packs = LanguagePack.Scan(languagesDirectory).Usable
            .Select(p => p.Culture)
            .Where(c => !c.Equals(Fallback))
            .Distinct()
            .OrderBy(Name, StringComparer.CurrentCultureIgnoreCase);
        return [Fallback, .. packs];
    }

    /// <summary>The languages installed next to this executable.</summary>
    public static IReadOnlyList<CultureInfo> InstalledHere() => Installed(LanguagePack.DirectoryHere);

    /// <summary>
    /// What a stored value resolves to. An explicit, installed language is used as is. <see cref="MatchWindows"/> — or
    /// anything not installed, such as a pack since removed — follows <paramref name="windows"/> up its parents
    /// (it-IT → it) to the first installed one, and falls back to English when Windows speaks none of them.
    /// </summary>
    public static CultureInfo Resolve(string? stored, IReadOnlyList<CultureInfo> installed, CultureInfo windows)
    {
        if (stored is not null && !stored.Equals(MatchWindows, StringComparison.OrdinalIgnoreCase)
            && installed.FirstOrDefault(c => c.Name.Equals(stored, StringComparison.OrdinalIgnoreCase)) is { } chosen)
        {
            return chosen;
        }

        for (var culture = windows; !culture.Equals(CultureInfo.InvariantCulture); culture = culture.Parent)
        {
            if (installed.Contains(culture))
            {
                return culture;
            }
        }

        return Fallback;
    }

    /// <summary>A language's name in that language, capitalised ("English", "Italiano") — what its own speaker looks for.</summary>
    public static string Name(CultureInfo culture)
    {
        var name = culture.NativeName;
        return name.Length == 0 ? culture.Name : char.ToUpper(name[0], culture) + name[1..];
    }

    /// <summary>
    /// Sets this run's UI language from the settings file. Called on the main thread before any window exists, so the
    /// UI thread and every thread started later use it. Only the UI language changes; number and date formatting keep
    /// following Windows.
    /// </summary>
    public static CultureInfo ApplyAtStartup(string settingsFilePath)
    {
        Windows = CultureInfo.CurrentUICulture;
        var culture = Resolve(ReadStored(settingsFilePath), InstalledHere(), Windows);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
        return culture;
    }

    private static string? ReadStored(string settingsFilePath)
    {
        try
        {
            if (!File.Exists(settingsFilePath))
            {
                return null;
            }

            var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(settingsFilePath));
            return stored?.FirstOrDefault(p => p.Key.Equals(LocalSettingsCatalog.LanguageKey, StringComparison.OrdinalIgnoreCase)).Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // The store reports an unreadable file itself when it loads; here it only means "no choice made".
            return null;
        }
    }
}
