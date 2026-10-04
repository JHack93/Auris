namespace Auris.Nexus.Settings;

/// <summary>
/// Display labels for a setting's options that cannot come from the resources (docs/nexus/05-screens.md §5.4, docs/nexus/09-localization.md §9).
/// The one case today is the language list: each language is named in itself ("Italiano"), whatever language the UI
/// is in, and a language pack installed later must be named without anyone adding a string for it.
///
/// The settings renderer asks here before it looks for a <c>SettingOption_*</c> string, and knows nothing about any
/// particular setting — the catalog that declares a setting registers its labels alongside it.
/// </summary>
public static class SettingOptionLabels
{
    private static readonly Dictionary<string, Func<string, string?>> BySetting = new(StringComparer.OrdinalIgnoreCase)
    {
        [LocalSettingsCatalog.LanguageKey] = option => option.Equals(UiLanguage.MatchWindows, StringComparison.OrdinalIgnoreCase)
            ? null // "System" is ordinary UI text, translated like any other.
            : UiLanguage.InstalledHere().FirstOrDefault(c => c.Name.Equals(option, StringComparison.OrdinalIgnoreCase)) is { } culture
                ? UiLanguage.Name(culture)
                : null,
    };

    /// <summary>The label for <paramref name="option"/> of <paramref name="settingKey"/>, or null to fall back to the resources.</summary>
    public static string? For(string settingKey, string option) =>
        BySetting.TryGetValue(settingKey, out var label) ? label(option) : null;
}
