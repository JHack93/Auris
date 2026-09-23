using Auris.Contracts.Pipe;
using Auris.Service.Hosting;
using Auris.Service.Settings;
using Serilog.Core;
using Serilog.Events;

namespace Auris.Service.Tests.Hosting;

/// <summary>
/// src/Auris.Service/CLAUDE.md §11: the file log keeps writing through a busy day, and "days" of retention means days.
/// Both used to be false — the size limit stopped the sink until midnight, and retention counted files.
/// </summary>
public class LogPipelineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "auris-service-log-" + Guid.NewGuid().ToString("N"));

    private AurisPaths Paths => new(_root);

    [Fact]
    public void LogVerbosity_CastsOntoSerilogsLevels()
    {
        foreach (var verbosity in Enum.GetValues<LogVerbosity>())
        {
            Assert.Equal(verbosity.ToString(), verbosity.ToLogEventLevel().ToString());
        }
    }

    [Fact]
    public void ReachingTheSizeLimit_RollsToANewFile_InsteadOfStoppingTheLog()
    {
        var logger = LogFileSinkBinder.BuildLogger(Paths, new LoggingLevelSwitch(LogEventLevel.Information), 14, maxFileSizeMb: 1, LogVerbosity.Warning);
        var line = new string('x', 1000);
        for (var i = 0; i < 2500; i++) // ~2.5 MB
        {
            logger.Information("{Index} {Line}", i, line);
        }

        logger.Information("the very last line");
        (logger as IDisposable)?.Dispose();

        var files = Directory.GetFiles(Paths.LogsDirectory, "service-*.log");
        Assert.True(files.Length >= 2, $"expected a roll, found {files.Length} file(s)");
        Assert.Contains(files, f => ReadShared(f).Contains("the very last line"));
    }

    [Fact]
    public void RetentionIsByAge_NotByFileCount()
    {
        Directory.CreateDirectory(Paths.LogsDirectory);
        var old = Path.Combine(Paths.LogsDirectory, "service-20200101.log");
        File.WriteAllText(old, "from long ago");
        var recent = Enumerable.Range(1, 40)
            .Select(i => Path.Combine(Paths.LogsDirectory, $"service-{DateTime.Today.AddDays(-1):yyyyMMdd}_{i:000}.log"))
            .ToList();
        recent.ForEach(path => File.WriteAllText(path, "recent"));

        var logger = LogFileSinkBinder.BuildLogger(Paths, new LoggingLevelSwitch(LogEventLevel.Information), retentionDays: 14, 10, LogVerbosity.Warning);
        logger.Information("opens today's file, which applies retention");
        (logger as IDisposable)?.Dispose();

        Assert.False(File.Exists(old), "a file older than the retention should be deleted");
        Assert.All(recent, path => Assert.True(File.Exists(path), $"{Path.GetFileName(path)} was deleted"));
    }

    [Fact]
    public void TheDefaults_AreTheSharedOnes()
    {
        var defaults = new ServiceSettings();

        Assert.Equal(LoggingSettings.DefaultVerbosity, defaults.LogVerbosity);
        Assert.Equal(LoggingSettings.DefaultRetentionDays, defaults.LogRetentionDays);
        Assert.Equal(LoggingSettings.DefaultMaxFileSizeMb, defaults.LogMaxFileSizeMb);
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return new StreamReader(stream).ReadToEnd();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
