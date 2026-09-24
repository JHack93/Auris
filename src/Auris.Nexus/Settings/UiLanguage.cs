using System.Globalization;
using System.Text.Json;

namespace Auris.Nexus.Settings;

/// <summary>
/// The UI language (src/Auris.Nexus/CLAUDE.md §9): which languages are installed, and which one this run uses.
///
/// Installed means "a satellite resource assembly is on disk" — English is built in, every other language is a
/// folder next to the executable holding <c>Auris.Nexus.resources.dll</c>. That is the shape an optional language
/// pack takes when Auris Setup adds one (src/Auris.Setup/CLAUDE.md), so a new pack appears in the list with no change
/// here.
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

    /// <summary>Windows' display language, as it was before <see cref="ApplyAtStartup"/> replaced it — what "Match Windows" follows.</summary>
    public static CultureInfo Windows { get; private set; } = CultureInfo.CurrentUICulture;

    private const string SatelliteFileName = "Auris.Nexus.resources.dll";

    /// <summary>English first, then every language with a satellite assembly under <paramref name="baseDirectory"/>.</summary>
    public static IReadOnlyList<CultureInfo> Installed(string baseDirectory)
    {
        var found = new List<CultureInfo> { Fallback };
        if (!Directory.Exists(baseDirectory))
        {
            return found;
        }

        foreach (var directory in Directory.EnumerateDirectories(baseDirectory))
        {
            if (!File.Exists(Path.Combine(directory, SatelliteFileName)) || TryGetCulture(Path.GetFileName(directory)) is not { } culture)
            {
                continue;
            }

            if (!found.Contains(culture))
            {
                found.Add(culture);
            }
        }

        return [found[0], .. found.Skip(1).OrderBy(Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The languages installed next to this executable.</summary>
    public static IReadOnlyList<CultureInfo> InstalledHere() => Installed(AppContext.BaseDirectory);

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

    private static CultureInfo? TryGetCulture(string name)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(name, predefinedOnly: true);
            return culture.Equals(CultureInfo.InvariantCulture) ? null : culture;
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }
}
