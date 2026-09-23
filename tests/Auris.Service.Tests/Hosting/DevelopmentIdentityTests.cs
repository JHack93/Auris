using System.Text.Json;
using Auris.Contracts.Pipe;

namespace Auris.Service.Tests.Hosting;

/// <summary>
/// src/Auris.Service/CLAUDE.md §7: a Development-environment Service runs beside an installed one because it takes its
/// own pipe and data directory. A Debug Nexus finds it through <see cref="PipeProtocol.DevelopmentPipeName"/>, so the
/// name in <c>appsettings.Development.json</c> and the shared constant must never drift apart — nothing else would
/// notice until a Debug Nexus silently failed to connect.
/// </summary>
public class DevelopmentIdentityTests
{
    [Fact]
    public void DevelopmentSettings_UseTheSharedDevelopmentPipeName()
    {
        var pipe = DevelopmentSettings().GetProperty("Auris").GetProperty("Pipe").GetProperty("Name").GetString();

        Assert.Equal(PipeProtocol.DevelopmentPipeName, pipe);
        Assert.NotEqual(PipeProtocol.DefaultPipeName, pipe);
    }

    [Fact]
    public void DevelopmentSettings_UseTheirOwnDataDirectory()
    {
        // The single-instance lock lives in the data directory (Hosting/SingleInstanceGuard.cs), so sharing the installed
        // one would refuse to start — or, with the installed Service stopped, overwrite its state.json.
        var directory = DevelopmentSettings().GetProperty("Auris").GetProperty("DataDirectory").GetString();

        Assert.False(string.IsNullOrWhiteSpace(directory));
    }

    private static JsonElement DevelopmentSettings()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Locate("src/Auris.Service/appsettings.Development.json")));
        return document.RootElement.Clone();
    }

    private static string Locate(string repoRelativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, repoRelativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"'{repoRelativePath}' not found above {AppContext.BaseDirectory}.");
    }
}
