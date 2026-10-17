using System.Diagnostics;
using System.Text.RegularExpressions;
using Auris.Service.Diagnostics;
using Auris.Service.Hosting;
using Auris.Service.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Auris.Service.Tests.Persistence;

/// <summary>
/// Auris Setup's <c>migrate-state.ps1</c> (docs/service/03-macro-architecture.md §3.7, docs/setup/05-install-steps.md §5), run as the
/// installer runs it — Windows PowerShell 5.1 with <c>-File</c> — against the kept fixture of each old major, then read back by this
/// Service. Lives here rather than in a Setup test project because what it proves is that the two agree.
/// </summary>
public class StateMigrationTests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string Script = Path.Combine(RepoRoot, "src", "Auris.Setup", "migrate-state.ps1");
    private static readonly string Fixture23 = Path.Combine(AppContext.BaseDirectory, "Persistence", "Fixtures", "state-2.3.json");

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Auris.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"No Auris.slnx above {AppContext.BaseDirectory}");
    }

    private static string NewDataDir()
    {
        var directory = Path.Combine(Path.GetTempPath(), "auris-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task<(int ExitCode, string Output)> MigrateAsync(string dataDir, int expectedMajor)
    {
        var start = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[]
                 {
                     "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Script,
                     "-ExpectedMajor", expectedMajor.ToString(), "-DataDir", dataDir,
                 })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("powershell.exe could not be started");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout + await stderr);
    }

    private static Task<PersistedState> LoadAsync(string dataDir)
    {
        var paths = new AurisPaths(Options.Create(new AurisOptions { DataDirectory = dataDir }));
        var manager = new JsonFilePersistenceManager(
            paths, TimeProvider.System, new ServiceDiagnostics(TimeProvider.System), NullLogger<JsonFilePersistenceManager>.Instance);
        return manager.LoadAsync(CancellationToken.None);
    }

    [Fact]
    public async Task From23_RewritesOnlyTheVersion_KeepsABackup_AndThisServiceReadsIt()
    {
        var dataDir = NewDataDir();
        var state = Path.Combine(dataDir, "state.json");
        File.Copy(Fixture23, state);
        var original = await File.ReadAllBytesAsync(state);

        var (exitCode, output) = await MigrateAsync(dataDir, PersistedState.CurrentSchemaVersion.Major);

        Assert.True(exitCode == 0, output);
        var expected = File.ReadAllText(Fixture23).Replace("\"schemaVersion\": \"2.3\"", $"\"schemaVersion\": \"{PersistedState.CurrentSchemaVersion.Major}.0\"");
        Assert.Equal(expected, await File.ReadAllTextAsync(state));
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(dataDir, "state.json.v2.bak")));
        Assert.False(File.Exists(state + ".new"));

        var loaded = await LoadAsync(dataDir);
        Assert.Equal(new SchemaVersion(PersistedState.CurrentSchemaVersion.Major, 0), loaded.SchemaVersion);
        Assert.Equal(2, loaded.Pods.Count);
        Assert.Equal("Scrivania — caffè", loaded.Pods[0].Name);
        Assert.Single(loaded.Pods[0].Tunables!.Overrides); // fixture pod 0 has one override
        Assert.Equal(@"USB\VID_1234&PID_5678\SN0001", Assert.Single(loaded.Audios).HardwareInstanceId);
    }

    [Fact]
    public async Task Retry_AfterAnInterruptedRun_StillMigrates()
    {
        var dataDir = NewDataDir();
        var state = Path.Combine(dataDir, "state.json");
        File.Copy(Fixture23, state);
        await File.WriteAllTextAsync(state + ".new", "half-written");
        await File.WriteAllTextAsync(state + ".v2.bak", "an older backup");

        var (exitCode, output) = await MigrateAsync(dataDir, 3);

        Assert.True(exitCode == 0, output);
        Assert.Contains("\"schemaVersion\": \"3.0\"", await File.ReadAllTextAsync(state));
        Assert.Equal(await File.ReadAllTextAsync(Fixture23), await File.ReadAllTextAsync(state + ".v2.bak"));
    }

    [Theory]
    [InlineData("""{ "schemaVersion": "3.0", "pods": [], "audios": [] }""")] // reinstall or repair
    [InlineData("""{ "schemaVersion": "3.4", "pods": [], "audios": [] }""")] // a newer minor of the same major
    [InlineData("""{ "schemaVersion": "4.0", "pods": [], "audios": [] }""")] // a downgrade: Service refuses it, Setup leaves it
    [InlineData("""{ "schemaVersion": "two" }""")]                          // unreadable: Service quarantines it
    [InlineData("")]
    public async Task NothingToMigrate_LeavesTheFileUntouched(string content)
    {
        var dataDir = NewDataDir();
        var state = Path.Combine(dataDir, "state.json");
        await File.WriteAllTextAsync(state, content);

        var (exitCode, output) = await MigrateAsync(dataDir, 3);

        Assert.True(exitCode == 0, output);
        Assert.Equal(content, await File.ReadAllTextAsync(state));
        Assert.Single(Directory.GetFiles(dataDir));
    }

    [Fact]
    public async Task NoFile_DoesNothing()
    {
        var dataDir = NewDataDir();

        var (exitCode, output) = await MigrateAsync(dataDir, 3);

        Assert.True(exitCode == 0, output);
        Assert.Empty(Directory.GetFiles(dataDir));
    }

    [Fact]
    public async Task AMajorWithNoStep_Fails_AndLeavesTheFileUntouched()
    {
        var dataDir = NewDataDir();
        var state = Path.Combine(dataDir, "state.json");
        const string content = """{ "schemaVersion": 1, "pods": [], "audios": [] }""";
        await File.WriteAllTextAsync(state, content);

        var (exitCode, output) = await MigrateAsync(dataDir, 3);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("no migration from state.json schema major 1", output);
        Assert.Equal(content, await File.ReadAllTextAsync(state));
    }

    [Fact]
    public void TheReleaseScript_ReadsTheMajorThisServiceDeclares()
    {
        // tools/release/state-schema.ps1 passes this to the installer; a change to the declaration that its pattern no
        // longer matches would stop the release build, but only at release time.
        var source = File.ReadAllText(Path.Combine(RepoRoot, "src", "Auris.Service", "Persistence", "PersistenceManager.cs"));
        var match = Regex.Match(source, @"CurrentSchemaVersion = new\((\d+), \d+\);");

        Assert.True(match.Success);
        Assert.Equal(PersistedState.CurrentSchemaVersion.Major, int.Parse(match.Groups[1].Value));
    }
}
