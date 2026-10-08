using System.Globalization;
using Auris.Nexus.Settings;

namespace Auris.Nexus.Theming;

/// <summary>
/// The UI size setting as a factor of the default size (docs/nexus/08-theming.md §8.10). The page takes it as
/// <c>--ui-scale</c>, which multiplies the 10px root every size is measured from, and every window size the host sets
/// in code (default, minimum, the splash) is multiplied by the same factor, so a window still fits what it shows.
/// </summary>
public static class UiScale
{
    /// <summary>The smallest factor any setting gives: below its minimum, a saved window size is a broken file, not a choice.</summary>
    public const double Smallest = 0.9;

    public static double Of(string? uiSize) => uiSize switch
    {
        LocalSettingsCatalog.UiSize.Small => Smallest,
        LocalSettingsCatalog.UiSize.Large => 1.2,
        _ => 1.0,
    };

    /// <summary>
    /// The factor in use. The splash is built before the settings store has loaded, so it reads the file itself, as
    /// the theme does — the store's default would show Medium to a user who chose Large.
    /// </summary>
    public static double Current(LocalSettingsStore settings) => Of(settings.IsLoaded
        ? settings.Get(LocalSettingsCatalog.UiSizeKey)
        : LocalSettingsStore.Peek(settings.FilePath, LocalSettingsCatalog.UiSizeKey));

    /// <summary>The factor as the page's CSS takes it.</summary>
    public static string ToCss(double scale) => scale.ToString(CultureInfo.InvariantCulture);
}
