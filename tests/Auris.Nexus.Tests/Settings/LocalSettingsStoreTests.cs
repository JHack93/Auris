using Auris.Contracts.Pipe;
using Auris.Nexus.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Nexus.Tests.Settings;

public class LocalSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"auris-nexus-tests-{Guid.NewGuid():N}");

    private LocalSettingsStore NewStore() =>
        new(Path.Combine(_directory, "settings.json"), NullLogger<LocalSettingsStore>.Instance);

    [Fact]
    public void ReportsCatalogDefaultsBeforeAnythingIsSaved()
    {
        var store = NewStore();

        var theme = store.All().Single(s => s.Key == LocalSettingsCatalog.ThemeKey);

        Assert.Equal("match-os", theme.Value);
        // The point of reusing Service's shape: the Settings screen's renderer can't tell the two sources apart.
        Assert.Equal(SettingOwner.Nexus, theme.Owner);
    }

    [Fact]
    public async Task PersistsAndReloadsAValue()
    {
        var store = NewStore();
        await store.SetAsync(LocalSettingsCatalog.ThemeKey, "dark");

        var reloaded = NewStore();
        await reloaded.LoadAsync();

        Assert.Equal("dark", reloaded.Get(LocalSettingsCatalog.ThemeKey));
    }

    [Fact]
    public async Task RejectsAValueOutsideTheDeclaredChoices() =>
        await Assert.ThrowsAsync<ArgumentException>(() => NewStore().SetAsync(LocalSettingsCatalog.ThemeKey, "sepia"));

    [Fact]
    public async Task ResetReturnsToTheCatalogDefault()
    {
        var store = NewStore();
        await store.SetAsync(LocalSettingsCatalog.ThemeKey, "light");

        await store.ResetAsync(LocalSettingsCatalog.ThemeKey);

        Assert.Equal("match-os", store.Get(LocalSettingsCatalog.ThemeKey));
    }

    [Fact]
    public async Task FallsBackToDefaultsWhenTheFileIsCorrupt()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "settings.json"), "{ not json");

        var store = NewStore();
        await store.LoadAsync();

        // Preferences, not state: a bad file must never be the reason Nexus won't start.
        Assert.Equal("match-os", store.Get(LocalSettingsCatalog.ThemeKey));
    }

    [Fact]
    public async Task IgnoresKeysItDoesNotKnow()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(
            Path.Combine(_directory, "settings.json"),
            """{"nexus.theme":"dark","nexus.from-a-newer-build":"x"}""");

        var store = NewStore();
        await store.LoadAsync();

        Assert.Equal("dark", store.Get(LocalSettingsCatalog.ThemeKey));
        Assert.DoesNotContain(store.All(), s => s.Key == "nexus.from-a-newer-build");
    }

    [Fact]
    public async Task ARestartSettingIsPendingUntilTheNextLoad()
    {
        var store = NewStore();
        await store.LoadAsync();

        // Language needs a restart: saved now, still running on the value it started with.
        await store.SetAsync(LocalSettingsCatalog.LanguageKey, "it-IT");
        var pending = store.All().Single(s => s.Key == LocalSettingsCatalog.LanguageKey);
        Assert.Equal("it-IT", pending.Value);
        Assert.Equal("auto", pending.RunningValue);

        // Theme applies live, so it is never pending.
        await store.SetAsync(LocalSettingsCatalog.ThemeKey, "dark");
        Assert.Null(store.All().Single(s => s.Key == LocalSettingsCatalog.ThemeKey).RunningValue);

        // Back to the running value clears it; and a fresh start (the restart) runs on what was saved.
        await store.SetAsync(LocalSettingsCatalog.LanguageKey, "auto");
        Assert.False(store.All().Single(s => s.Key == LocalSettingsCatalog.LanguageKey).IsRestartPending);

        await store.SetAsync(LocalSettingsCatalog.LanguageKey, "it-IT");
        var restarted = NewStore();
        await restarted.LoadAsync();
        Assert.Null(restarted.All().Single(s => s.Key == LocalSettingsCatalog.LanguageKey).RunningValue);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
