using System.Globalization;
using Auris.Nexus.Resources;
using Auris.Nexus.Settings;

namespace Auris.Nexus.Tests.Settings;

/// <summary>
/// The UI language (docs/nexus/09-localization.md §9): installed means a language pack on disk that fits this build, and whatever is
/// chosen — or whatever Windows speaks — resolves to an installed language, English when nothing else fits.
/// </summary>
public class UiLanguageTests : IDisposable
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it");
    private static readonly IReadOnlyList<CultureInfo> EnglishAndItalian = [English, Italian];

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"auris-nexus-lang-{Guid.NewGuid():N}");

    [Fact]
    public void MatchWindows_FollowsWindowsThroughItsParentLanguage() =>
        Assert.Equal(Italian, UiLanguage.Resolve(UiLanguage.MatchWindows, EnglishAndItalian, CultureInfo.GetCultureInfo("it-IT")));

    [Fact]
    public void MatchWindows_FallsBackToEnglish_ForALanguageThatIsNotInstalled() =>
        Assert.Equal(English, UiLanguage.Resolve(UiLanguage.MatchWindows, EnglishAndItalian, CultureInfo.GetCultureInfo("ja-JP")));

    [Fact]
    public void AnExplicitInstalledLanguage_WinsOverWindows() =>
        Assert.Equal(English, UiLanguage.Resolve("en", EnglishAndItalian, CultureInfo.GetCultureInfo("it-IT")));

    [Fact]
    public void AChoiceNoLongerInstalled_FollowsWindowsInstead() =>
        Assert.Equal(Italian, UiLanguage.Resolve("fr", EnglishAndItalian, CultureInfo.GetCultureInfo("it-IT")));

    [Fact]
    public void Installed_IsEnglishPlusEveryPackThatFitsThisBuild()
    {
        WritePack("it", StringContract.Current);
        WritePack("fr", StringContract.Current + 1); // written for another build's keys
        WritePack("de", StringContract.Current, language: "es"); // manifest disagrees with its folder
        Directory.CreateDirectory(Path.Combine(_directory, "ja")); // no manifest
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_directory, "pt")).FullName, LanguagePack.ManifestFileName), "{");

        Assert.Equal([English, Italian], UiLanguage.Installed(_directory));
        Assert.Equal(4, LanguagePack.Scan(_directory).Rejected.Count);
    }

    [Fact]
    public void AManifestThatNamesItsType_MustNameLanguage()
    {
        WritePack("it", StringContract.Current, type: "language");
        WritePack("fr", StringContract.Current, type: "theme"); // another type's package, in the wrong folder

        Assert.Equal([English, Italian], UiLanguage.Installed(_directory));
        Assert.Contains("'theme' package", Assert.Single(LanguagePack.Scan(_directory).Rejected));
    }

    [Fact]
    public void Installed_IsJustEnglish_WithNoPacks() =>
        Assert.Equal([English], UiLanguage.Installed(_directory));

    [Fact]
    public void ALanguageIsNamedInItself() =>
        Assert.Equal("Italiano", UiLanguage.Name(Italian));

    [Fact]
    public void ThisBuild_ShipsItalian_AndNamesItInTheLanguageList()
    {
        Assert.Contains(Italian, UiLanguage.InstalledHere());
        Assert.Equal("Italiano", SettingOptionLabels.For(LocalSettingsCatalog.LanguageKey, "it"));
        Assert.Null(SettingOptionLabels.For(LocalSettingsCatalog.LanguageKey, UiLanguage.MatchWindows));
        Assert.Null(SettingOptionLabels.For(LocalSettingsCatalog.ThemeKey, "dark"));
    }

    private void WritePack(string folder, int contract, string? language = null, string? type = null)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_directory, folder)).FullName;
        var typeProperty = type is null ? "" : $"\"type\": \"{type}\", ";
        File.WriteAllText(Path.Combine(directory, LanguagePack.ManifestFileName),
            $$"""{ {{typeProperty}}"language": "{{language ?? folder}}", "nativeName": "x", "contract": {{contract}}, "version": 1 }""");
        File.WriteAllText(Path.Combine(directory, LanguagePack.StringsFileName), "{}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
