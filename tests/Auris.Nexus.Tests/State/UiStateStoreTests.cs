using Auris.Nexus.Hosting;
using Auris.Nexus.State;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Nexus.Tests.State;

public class UiStateStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"auris-nexus-tests-{Guid.NewGuid():N}");

    private string FilePath => Path.Combine(_directory, "ui-state.json");

    private UiStateStore NewStore() => new(FilePath, NullLogger<UiStateStore>.Instance);

    [Fact]
    public async Task StartsEmptyWithoutAFile()
    {
        var store = NewStore();
        await store.LoadAsync();

        Assert.Equal(new SavedUiState(), store.Current);
    }

    [Fact]
    public async Task PersistsAndReloadsEveryField()
    {
        var saved = new SavedUiState
        {
            MainWindow = new WindowBounds(10, 20, 1200, 800),
            MainWindowMaximized = true,
            TraceDock = TraceDock.Right,
            TraceBottomSize = 300,
            TraceRightSize = 420,
            TraceWindow = new WindowBounds(-1500, 40, 600, 400),
        };
        await NewStore().UpdateAsync(_ => saved);

        var reloaded = NewStore();
        await reloaded.LoadAsync();

        Assert.Equal(saved, reloaded.Current);
    }

    [Fact]
    public async Task WritesTheDockPositionByName()
    {
        await NewStore().UpdateAsync(state => state with { TraceDock = TraceDock.Right });

        // Readable by a person looking at the file, and not tied to the enum's declaration order.
        Assert.Contains("\"right\"", await File.ReadAllTextAsync(FilePath));
    }

    [Fact]
    public async Task FallsBackToDefaultsWhenTheFileIsCorrupt()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(FilePath, "{ not json");

        var store = NewStore();
        await store.LoadAsync();

        Assert.Equal(new SavedUiState(), store.Current);
    }

    [Fact]
    public async Task ConcurrentUpdatesAllLand()
    {
        var store = NewStore();

        // Saves arrive from several UI events at once (a resize ending while the trace layout changes); none may
        // be lost, and none may break the shared temporary file.
        await Task.WhenAll(
            store.UpdateAsync(state => state with { TraceBottomSize = 111 }),
            store.UpdateAsync(state => state with { TraceRightSize = 222 }),
            store.UpdateAsync(state => state with { MainWindowMaximized = true }));

        var reloaded = NewStore();
        await reloaded.LoadAsync();
        Assert.Equal(111, reloaded.Current.TraceBottomSize);
        Assert.Equal(222, reloaded.Current.TraceRightSize);
        Assert.True(reloaded.Current.MainWindowMaximized);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
