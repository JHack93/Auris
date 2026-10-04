using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Settings;
using Auris.Nexus.State;
using Auris.Nexus.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Nexus.Tests.Settings;

/// <summary>
/// docs/root/05-interoperability.md §5.2, "Mirrored settings": one row for the user, one value per component, Service's value
/// authoritative. The logging settings are the case that set the rule.
/// </summary>
public class MirroredSettingsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "auris-nexus-mirror-" + Guid.NewGuid().ToString("N"));

    private LocalSettingsStore NewStore() =>
        new(Path.Combine(_directory, "settings.json"), NullLogger<LocalSettingsStore>.Instance);

    private static SettingInfo ServiceSetting(string key, string value) =>
        new(key, value, "information", "d", SettingCategory.Logging, SettingOwner.Service, "choice",
            LoggingSettings.VerbosityNames, null, null, false);

    private static FakeService ServiceWith(Func<IReadOnlyList<SettingInfo>> settings)
    {
        var service = new FakeService()
            .On("status", Fixtures.Ready())
            .On("list-pods", Array.Empty<PodInfo>())
            .On("list-audio", Array.Empty<AudioInfo>())
            .On("get-setting", _ => settings())
            .On("set-setting", line => ServiceSetting(LoggingSettings.VerbosityKey, line.Split("--value ")[1].Trim()))
            .On("reset-setting", _ => ServiceSetting(LoggingSettings.VerbosityKey, "information"));
        service.Start();
        return service;
    }

    [Fact]
    public void EveryMirroredServiceKey_HasALocalCopyInTheCatalog()
    {
        foreach (var local in MirroredSettings.ServiceToLocal.Values)
        {
            Assert.Contains(LocalSettingsCatalog.Defaults, s => s.Key == local);
        }
    }

    [Fact]
    public void TheLocalCopies_TakeTheirShapeFromTheSharedDefinitions()
    {
        var retention = Assert.Single(LocalSettingsCatalog.Defaults, s => s.Key == LocalSettingsCatalog.LogRetentionDaysKey);
        Assert.Equal(LoggingSettings.MinRetentionDays, retention.Min);
        Assert.Equal(LoggingSettings.MaxRetentionDays, retention.Max);
        Assert.Equal(LoggingSettings.RetentionDaysDescription, retention.Description);

        var size = Assert.Single(LocalSettingsCatalog.Defaults, s => s.Key == LocalSettingsCatalog.LogMaxFileSizeKey);
        Assert.True(size.IsDeveloperTool);
    }

    [Fact]
    public async Task SyncFromService_CopiesServicesValueIntoTheLocalCopy()
    {
        await using var service = ServiceWith(() => [ServiceSetting(LoggingSettings.VerbosityKey, "debug")]);
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();
        var store = NewStore();
        using var mirror = new SettingsMirror(client, store, NullLogger<SettingsMirror>.Instance);

        await mirror.SyncFromServiceAsync();

        Assert.Equal("debug", store.Get(LocalSettingsCatalog.LogVerbosityKey));
    }

    [Fact]
    public async Task ASettingChangedPush_ReachesTheLocalCopy()
    {
        await using var service = ServiceWith(() => []);
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();
        var store = NewStore();
        var copied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.SettingChanged += s => { if (s.Key == LocalSettingsCatalog.LogVerbosityKey) copied.TrySetResult(); };
        using var mirror = new SettingsMirror(client, store, NullLogger<SettingsMirror>.Instance);

        await service.PublishAsync(PipeEventNames.SettingChanged, ServiceSetting(LoggingSettings.VerbosityKey, "warning"));

        await copied.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("warning", store.Get(LocalSettingsCatalog.LogVerbosityKey));
    }

    [Fact]
    public async Task ChangingTheOneRow_WritesServiceAndTheLocalCopy()
    {
        await using var service = ServiceWith(() => [ServiceSetting(LoggingSettings.VerbosityKey, "information")]);
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();
        using var state = new NexusState(client, NullLogger<NexusState>.Instance);
        var store = NewStore();
        var view = new SettingsView(client, state, store);
        await view.LoadAsync();

        var row = Assert.Single(view.Grouped().SelectMany(g => g.Settings), s => s.Key == LoggingSettings.VerbosityKey);
        await view.ApplyAsync(row, "verbose");

        Assert.Contains(service.Received, line => line.StartsWith("set-setting", StringComparison.Ordinal) && line.Contains("verbose"));
        Assert.Equal("verbose", store.Get(LocalSettingsCatalog.LogVerbosityKey));
    }

    [Fact]
    public async Task TheLocalCopy_IsNeverARowBesideTheServiceRowItMirrors()
    {
        await using var service = ServiceWith(() => [ServiceSetting(LoggingSettings.VerbosityKey, "information")]);
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();
        using var state = new NexusState(client, NullLogger<NexusState>.Instance);
        var view = new SettingsView(client, state, NewStore());
        await view.LoadAsync();

        var rows = view.Grouped().SelectMany(g => g.Settings).ToList();

        Assert.Contains(rows, s => s.Key == LoggingSettings.VerbosityKey);
        Assert.DoesNotContain(rows, s => MirroredSettings.IsLocalMirror(s.Key));
    }

    [Fact]
    public void WithoutServicesCatalog_TheLocalCopyStandsIn()
    {
        var client = new NexusClient(new NexusClientOptions(), NullLogger<NexusClient>.Instance);
        using var state = new NexusState(client, NullLogger<NexusState>.Instance);
        var view = new SettingsView(client, state, NewStore());

        var rows = view.Grouped().SelectMany(g => g.Settings).ToList();

        Assert.Contains(rows, s => s.Key == LocalSettingsCatalog.LogVerbosityKey);
        Assert.Contains(rows, s => s.Key == LocalSettingsCatalog.LogRetentionDaysKey);
#if AURIS_DEV_TOOLS
        Assert.Contains(rows, s => s.Key == LocalSettingsCatalog.LogMaxFileSizeKey);
#else
        Assert.DoesNotContain(rows, s => s.Key == LocalSettingsCatalog.LogMaxFileSizeKey);
#endif
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
