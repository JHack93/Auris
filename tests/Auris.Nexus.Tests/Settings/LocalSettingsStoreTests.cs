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
    public async Task ConcurrentSets_AllSave_AndTheFileHoldsTheLastValue()
    {
        // A mirrored setting is set by the Settings page and by the mirror's push at once (docs/nexus/10-settings-logs.md §10);
        // two saves used to race on the same temporary file and one threw IOException.
        var store = NewStore();

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            Task.Run(() => store.SetAsync(LocalSettingsCatalog.LogVerbosityKey, "debug"))));
        await store.SetAsync(LocalSettingsCatalog.LogVerbosityKey, "error");

        var reloaded = NewStore();
        await reloaded.LoadAsync();
        Assert.Equal("error", reloaded.Get(LocalSettingsCatalog.LogVerbosityKey));
    }

    [Fact]
    public async Task Peek_ReadsAStoredValueWithoutLoadingTheStore()
    {
        var store = NewStore();
        await store.SetAsync(LocalSettingsCatalog.ThemeKey, "light");

        // What the splash relies on: the value as saved, before any store has loaded the file.
        Assert.Equal("light", LocalSettingsStore.Peek(store.FilePath, LocalSettingsCatalog.ThemeKey));
    }

    [Fact]
    public async Task Peek_IsNullForAMissingFileOrKeyOrAnUnreadableFile()
    {
        var path = Path.Combine(_directory, "settings.json");
        Assert.Null(LocalSettingsStore.Peek(path, LocalSettingsCatalog.ThemeKey));

        await NewStore().SetAsync(LocalSettingsCatalog.LanguageKey, "it");
        Assert.Null(LocalSettingsStore.Peek(path, LocalSettingsCatalog.ThemeKey));

        await File.WriteAllTextAsync(path, "{ not json");
        Assert.Null(LocalSettingsStore.Peek(path, LocalSettingsCatalog.ThemeKey));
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

    /// <summary>Theme and language apply live (docs/nexus/08-theming.md §8.2, docs/nexus/09-localization.md §9), so neither is ever pending a restart.</summary>
    [Fact]
    public async Task LiveSettingsAreNeverPending()
    {
        var store = NewStore();
        await store.LoadAsync();

        await store.SetAsync(LocalSettingsCatalog.ThemeKey, "dark");
        await store.SetAsync(LocalSettingsCatalog.LanguageKey, "it");

        Assert.Null(store.All().Single(s => s.Key == LocalSettingsCatalog.ThemeKey).RunningValue);
        Assert.Null(store.All().Single(s => s.Key == LocalSettingsCatalog.LanguageKey).RunningValue);
    }

#if AURIS_DEV_TOOLS
    // Nexus's only restart-required settings are its developer ones, so this is a developer-build test.
    [Fact]
    public async Task ARestartSettingIsPendingUntilTheNextLoad()
    {
        var key = DevConnectionSettings.TraceHistoryKey;
        var store = NewStore();
        await store.LoadAsync();
        var started = store.All().Single(s => s.Key == key).Value;

        // Saved now, still running on the value it started with.
        await store.SetAsync(key, "500");
        var pending = store.All().Single(s => s.Key == key);
        Assert.Equal("500", pending.Value);
        Assert.Equal(started, pending.RunningValue);

        // Back to the running value clears it; and a fresh start (the restart) runs on what was saved.
        await store.SetAsync(key, started);
        Assert.False(store.All().Single(s => s.Key == key).IsRestartPending);

        await store.SetAsync(key, "500");
        var restarted = NewStore();
        await restarted.LoadAsync();
        Assert.Null(restarted.All().Single(s => s.Key == key).RunningValue);
    }
#endif

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
