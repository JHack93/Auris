using System.Resources;
using System.Text.RegularExpressions;
using Auris.Contracts.Pipe;
using Auris.Nexus.Hosting;
using Auris.Nexus.Resources;
using Auris.Nexus.Settings;
using Auris.Nexus.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace Auris.Nexus.Tests.Resources;

/// <summary>
/// The UI's strings, checked the way the app actually reaches them. Two failures these guard against were both
/// silent on screen — a missing string renders as its own key, not as an error:
/// the localizer looking for the wrong resource name (every string on screen was its key until 2026-09-22), and a
/// key used in markup that the resx never gained.
/// </summary>
public partial class UiTextTests
{
    [Fact]
    public void TheLocalizerTheUiIsGiven_FindsTheResourceFile()
    {
        using var services = new ServiceCollection().AddLogging().AddNexusBackend().AddNexusUi().BuildServiceProvider();
        var localizer = services.GetRequiredService<IStringLocalizer<UiText>>();

        var name = localizer["App_Name"];

        Assert.False(name.ResourceNotFound, $"looked for resource '{name.SearchedLocation}'");
        Assert.Equal("Auris Nexus", name.Value);
    }

    /// <summary>docs/nexus/09-localization.md §9: the language applies the moment it is saved, with no restart — the localizer follows the setting.</summary>
    [Fact]
    public async Task TheLocalizer_FollowsALanguageChangeLive()
    {
        var directory = Directory.CreateTempSubdirectory("auris-nexus-lang-").FullName;
        try
        {
            var store = new LocalSettingsStore(Path.Combine(directory, "settings.json"),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<LocalSettingsStore>.Instance);
            using var language = new UiLanguageService(store);
            var localizer = new UiTextLocalizer(language, Microsoft.Extensions.Logging.Abstractions.NullLogger<UiTextLocalizer>.Instance);
            var changed = 0;
            language.Changed += () => changed++;

            await store.SetAsync(LocalSettingsCatalog.LanguageKey, "it");
            Assert.Equal("Impostazioni", localizer["Nav_Settings"].Value);

            await store.SetAsync(LocalSettingsCatalog.LanguageKey, "en");
            Assert.Equal("Settings", localizer["Nav_Settings"].Value);
            Assert.Equal(2, changed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void EveryKeyTheSourceNamesLiterally_ExistsInTheResx()
    {
        var known = ResxKeys();
        var missing = SourceFiles()
            .SelectMany(file => LiteralKey().Matches(File.ReadAllText(file))
                .Select(m => (Key: m.Groups["key"].Value, File: Path.GetFileName(file))))
            .Where(use => !known.Contains(use.Key))
            .Select(use => $"{use.Key} ({use.File})")
            .Distinct()
            .ToList();

        Assert.True(missing.Count == 0, "Keys used but not in UiText.resx: " + string.Join(", ", missing));
    }

    /// <summary>The category heading key is built from the enum, so no literal ever names it.</summary>
    /// <summary>
    /// An error message says what failed in the user's language; the technical reason goes to DevDetail, never into
    /// a placeholder, where an exception's English text and paths reached the user (docs/nexus/09-localization.md §9).
    /// Trace_ is the dev-only trace terminal, where the reason is the point.
    /// </summary>
    [Fact]
    public void NoErrorMessage_TakesTheTechnicalReasonAsAPlaceholder()
    {
        var found = System.Xml.Linq.XDocument.Load(Path.Combine(NexusSourceRoot(), "Resources", "UiText.resx")).Root!
            .Elements("data")
            .Select(e => (Name: (string)e.Attribute("name")!, Value: (string?)e.Element("value") ?? ""))
            .Where(d => (d.Name.Contains("Error", StringComparison.Ordinal) || d.Name.Contains("Failed", StringComparison.Ordinal))
                        && !d.Name.StartsWith("Trace_", StringComparison.Ordinal)
                        && d.Value.Contains('{'))
            .Select(d => $"{d.Name} = {d.Value}")
            .ToList();

        Assert.True(found.Count == 0, "Error messages with a placeholder (show the reason with DevDetail instead):\n" + string.Join("\n", found));
    }

    [Fact]
    public void EverySettingCategory_HasAHeading()
    {
        var known = ResxKeys();
        var missing = Enum.GetNames<SettingCategory>().Where(c => !known.Contains("Settings_Category_" + c)).ToList();

        Assert.True(missing.Count == 0, "Categories with no heading: " + string.Join(", ", missing));
    }

    /// <summary>
    /// docs/nexus/09-localization.md §9: a pack kept in the repo covers every key. A missing one would silently show English in the middle of another
    /// language, which nobody reviewing the translation would ever see. (A pack in the field may lag behind; that is
    /// what the fallback is for, not what the repo ships.)
    /// </summary>
    [Fact]
    public void EveryRepoPack_HasExactlyTheNeutralKeys_AndFitsThisBuild()
    {
        var neutral = ResxKeys();
        var packs = Directory.GetDirectories(Path.Combine(NexusSourceRoot(), LanguagePack.RelativeDirectory));
        Assert.NotEmpty(packs);

        var (usable, rejected) = LanguagePack.Scan(Path.Combine(NexusSourceRoot(), LanguagePack.RelativeDirectory));
        Assert.True(rejected.Count == 0, string.Join("; ", rejected));

        // English's repo folder is only its manifest: publish-packages.ps1 builds its strings from this very resx.
        Assert.Contains(usable, p => p.Culture.Name == "en");
        foreach (var pack in usable.Where(p => p.Culture.Name != "en"))
        {
            var strings = pack.ReadStrings(out var problem);
            Assert.True(strings is not null, $"{pack.Culture.Name}: {problem}");
            var missing = neutral.Except(strings.Keys).ToList();
            var extra = strings.Keys.Except(neutral).ToList();
            Assert.True(missing.Count == 0 && extra.Count == 0,
                $"{pack.Culture.Name}: missing {string.Join(", ", missing)}; extra {string.Join(", ", extra)}");
        }
    }

    /// <summary>A pack in the field may predate a key, or be damaged: either way the UI shows English, never a key.</summary>
    [Fact]
    public async Task AKeyThePackLacks_FallsBackToEnglish_AndAnUnreadablePackShowsEnglish()
    {
        var directory = Directory.CreateTempSubdirectory("auris-nexus-lang-").FullName;
        try
        {
            var partial = Path.Combine(directory, "partial");
            var broken = Path.Combine(directory, "broken");
            WritePack(partial, "it", """{ "Nav_Settings": "Impostazioni" }""");
            WritePack(broken, "it", "not json");
            var store = new LocalSettingsStore(Path.Combine(directory, "settings.json"),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<LocalSettingsStore>.Instance);
            using var language = new UiLanguageService(store);
            var logger = Microsoft.Extensions.Logging.Abstractions.NullLogger<UiTextLocalizer>.Instance;
            var fromPartial = new UiTextLocalizer(language, logger, partial);
            var fromBroken = new UiTextLocalizer(language, logger, broken);

            // Italian is installed in this build's output (the repo pack), so the setting resolves to it.
            await store.SetAsync(LocalSettingsCatalog.LanguageKey, "it");

            Assert.Equal("Impostazioni", fromPartial["Nav_Settings"].Value);
            Assert.Equal("Auris Nexus", fromPartial["App_Name"].Value);
            Assert.False(fromPartial["App_Name"].ResourceNotFound);
            Assert.Equal("Settings", fromBroken["Nav_Settings"].Value);
        }
        finally
        {
            // The service sets the process-wide default for new threads; left at Italian, it changes what later tests start from.
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = null;
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// An English pack is shown over the built-in English — how an English fix ships without an app release — and the
    /// built-in English still answers every key the pack lacks.
    /// </summary>
    [Fact]
    public async Task AnEnglishPack_OverridesTheBuiltInText_WhichStaysTheFallback()
    {
        var directory = Directory.CreateTempSubdirectory("auris-nexus-lang-").FullName;
        try
        {
            WritePack(directory, "en", """{ "Nav_Settings": "Preferences" }""");
            var store = new LocalSettingsStore(Path.Combine(directory, "settings.json"),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<LocalSettingsStore>.Instance);
            using var language = new UiLanguageService(store);
            var localizer = new UiTextLocalizer(language, Microsoft.Extensions.Logging.Abstractions.NullLogger<UiTextLocalizer>.Instance, directory);

            await store.SetAsync(LocalSettingsCatalog.LanguageKey, "en");

            Assert.Equal("Preferences", localizer["Nav_Settings"].Value);
            Assert.Equal("Auris Nexus", localizer["App_Name"].Value);
            Assert.Equal(["en"], UiLanguage.Installed(directory).Select(c => c.Name)); // listed once
        }
        finally
        {
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = null;
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void WritePack(string directory, string culture, string strings)
    {
        var folder = Directory.CreateDirectory(Path.Combine(directory, culture)).FullName;
        File.WriteAllText(Path.Combine(folder, LanguagePack.ManifestFileName),
            $$"""{ "language": "{{culture}}", "nativeName": "x", "contract": {{StringContract.Current}}, "version": 1 }""");
        File.WriteAllText(Path.Combine(folder, LanguagePack.StringsFileName), strings);
    }
    internal static HashSet<string> ResxKeys()
    {
        using var reader = new ResXResourceReaderShim(Path.Combine(NexusSourceRoot(), "Resources", "UiText.resx"));
        return reader.Keys;
    }

    private static IEnumerable<string> SourceFiles() => NexusSource.Files(".razor", ".cs");

    private static string NexusSourceRoot() => NexusSource.Root;

    /// <summary>
    /// A key handed straight to the localizer (<c>T["Key"]</c>, <c>T["Key", arg]</c>), or a status/nav label key
    /// carried in a record and looked up later.
    /// </summary>
    [GeneratedRegex("""(?:T\["|"(?=(?:PodStatus|AudioStatus|Nav)_))(?<key>[A-Za-z][A-Za-z0-9]*_[A-Za-z0-9_]+)"(?!\s*\+)""")]
    private static partial Regex LiteralKey();

    /// <summary>Reads just the data names out of a .resx — enough for a key check, with no WinForms dependency.</summary>
    private sealed class ResXResourceReaderShim(string path) : IDisposable
    {
        public HashSet<string> Keys { get; } =
            [.. System.Xml.Linq.XDocument.Load(path).Root!.Elements("data").Select(e => (string)e.Attribute("name")!)];

        public void Dispose()
        {
        }
    }
}
