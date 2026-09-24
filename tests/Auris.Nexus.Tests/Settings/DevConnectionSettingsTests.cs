using Auris.Contracts.Pipe;
using Auris.Nexus.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Nexus.Tests.Settings;

/// <summary>
/// The connection-timing knobs are a developer's tool, not a user's: a companion app is expected to keep its own
/// connection up unconfigured. These tests pin that as a build fact, not a UI convention — in a Release build the
/// settings are not in the catalog at all, so there is nothing to hide, disable or get wrong.
/// </summary>
public class DevConnectionSettingsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"auris-nexus-tests-{Guid.NewGuid():N}");

    private LocalSettingsStore NewStore() =>
        new(Path.Combine(_directory, "settings.json"), NullLogger<LocalSettingsStore>.Instance);

    [Fact]
    public void ConnectionKnobsExistOnlyInADevBuild()
    {
        var connectionKeys = LocalSettingsCatalog.Defaults.Where(s => s.Category == SettingCategory.Developer).ToList();

#if AURIS_DEV_TOOLS
        Assert.NotEmpty(connectionKeys);
        Assert.All(connectionKeys, s => Assert.Equal(SettingOwner.Nexus, s.Owner));
        Assert.All(connectionKeys, s => Assert.NotNull(s.Scope));
        Assert.Equal(SettingScope.Nexus, Assert.Single(connectionKeys, s => s.Key == DevConnectionSettings.ServiceStartTimeoutKey).Scope);
        Assert.Equal(SettingScope.Nexus, Assert.Single(connectionKeys, s => s.Key == DevConnectionSettings.TraceHistoryKey).Scope);
        Assert.Equal(SettingScope.NexusService, Assert.Single(connectionKeys, s => s.Key == DevConnectionSettings.ConnectTimeoutKey).Scope);
#else
        Assert.Empty(connectionKeys);
#endif
    }

    [Fact]
    public void NoConnectionKnobEverLandsInAUserFacingCategory() =>
        Assert.DoesNotContain(
            LocalSettingsCatalog.Defaults,
            s => s.Key.Contains("reconnect", StringComparison.OrdinalIgnoreCase) && s.Category != SettingCategory.Developer);

#if AURIS_DEV_TOOLS
    [Fact]
    public async Task AnOverrideReplacesTheShippedPolicy()
    {
        var store = NewStore();
        await store.SetAsync(DevConnectionSettings.ReconnectMaxAttemptsKey, "3");
        await store.SetAsync(DevConnectionSettings.ReconnectInitialDelayKey, "750");

        var options = DevConnectionSettings.Apply(new Auris.Nexus.Client.NexusClientOptions(), store);

        Assert.Equal(3, options.ReconnectMaxAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(750), options.ReconnectInitialDelay);
    }

    [Fact]
    public void UntouchedSettingsKeepTheShippedDefaults()
    {
        var shipped = new Auris.Nexus.Client.NexusClientOptions();

        var options = DevConnectionSettings.Apply(shipped, NewStore());

        Assert.Equal(shipped, options);
    }

    [Fact]
    public async Task ARangedSettingRejectsAValueOutsideItsBounds() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => NewStore().SetAsync(DevConnectionSettings.ReconnectMaxAttemptsKey, "5000"));
#endif

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
