using Auris.Contracts.Pipe;
using Auris.Nexus.Hosting;
using Auris.Nexus.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog.Events;

namespace Auris.Nexus.Tests.Hosting;

/// <summary>
/// docs/nexus/10-settings-logs.md §10: Nexus's own log file, and the ways a log can go quiet that it is built not to.
/// Serilog's <c>Log.Logger</c> is process-global, so these run one at a time.
/// </summary>
[Collection(SerilogGlobal.Name)]
public class NexusLoggingTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "auris-nexus-log-" + Guid.NewGuid().ToString("N"));

    private string LogsDirectory => Path.Combine(_directory, "logs");

    [Fact]
    public void LogVerbosity_CastsOntoSerilogsLevels()
    {
        foreach (var verbosity in Enum.GetValues<LogVerbosity>())
        {
            Assert.Equal(verbosity.ToString(), NexusLogging.ToSerilog(verbosity).ToString());
        }
    }

    [Fact]
    public void WritesToADatedFileInItsLogsDirectory()
    {
        using (var logging = new NexusLogging(LogsDirectory))
        {
            logging.Start();
            Serilog.Log.Information("hello from the test");
        }

        var file = Assert.Single(Directory.GetFiles(LogsDirectory, "nexus-*.log"));
        Assert.Contains("hello from the test", File.ReadAllText(file));
    }

    [Fact]
    public async Task ReachingTheSizeLimit_RollsToANewFile_InsteadOfStoppingTheLog()
    {
        using (var logging = new NexusLogging(LogsDirectory))
        {
            logging.Start(); // 10 MB default; lowered below to the 1 MB minimum through the setting, as a user would
            var store = new LocalSettingsStore(Path.Combine(_directory, "settings.json"), NullLogger<LocalSettingsStore>.Instance);
            logging.Follow(store);
            await store.SetAsync(LocalSettingsCatalog.LogMaxFileSizeKey, "1");

            var line = new string('x', 1000);
            for (var i = 0; i < 2500; i++) // ~2.5 MB
            {
                Serilog.Log.Warning("{Index} {Line}", i, line); // the default level once the store is followed
            }

            Serilog.Log.Warning("the very last line");
        }

        var files = Directory.GetFiles(LogsDirectory, "nexus-*.log");
        Assert.True(files.Length >= 2, $"expected a roll, found {files.Length} file(s)");
        Assert.Contains(files, f => File.ReadAllText(f).Contains("the very last line"));
    }

    [Fact]
    public void RetentionIsByAge_NotByFileCount()
    {
        Directory.CreateDirectory(LogsDirectory);
        var old = Path.Combine(LogsDirectory, "nexus-20200101.log");
        File.WriteAllText(old, "from long ago");
        // Recent files, well beyond Serilog's default count limit of 31 — none of them may be deleted for being many.
        var recent = Enumerable.Range(1, 40)
            .Select(i => Path.Combine(LogsDirectory, $"nexus-{DateTime.Today.AddDays(-1):yyyyMMdd}_{i:000}.log"))
            .ToList();
        recent.ForEach(path => File.WriteAllText(path, "recent"));

        using (var logging = new NexusLogging(LogsDirectory))
        {
            logging.Start();
            Serilog.Log.Information("opens today's file, which applies retention");
        }

        Assert.False(File.Exists(old), "a file older than the retention should be deleted");
        Assert.All(recent, path => Assert.True(File.Exists(path), $"{Path.GetFileName(path)} was deleted"));
    }

    [Fact]
    public async Task TheLevel_FollowsTheSettingLive()
    {
        using var logging = new NexusLogging(LogsDirectory);
        logging.Start();
        var store = new LocalSettingsStore(Path.Combine(_directory, "settings.json"), NullLogger<LocalSettingsStore>.Instance);
        logging.Follow(store);

        await store.SetAsync(LocalSettingsCatalog.LogVerbosityKey, "error");

        Assert.Equal(LogEventLevel.Error, logging.MinimumLevel);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A handle still closing; the temp directory is cleaned up by the OS eventually.
        }
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SerilogGlobal
{
    public const string Name = "Serilog global logger";
}
