using Microsoft.Extensions.Options;

namespace Auris.Service.Hosting;

/// <summary>File-system layout under <c>%ProgramData%\Auris</c> (root CLAUDE.md §4.4, src/Auris.Service/CLAUDE.md §10.5).</summary>
public sealed class AurisPaths
{
    public AurisPaths(IOptions<AurisOptions> options)
        : this(options.Value.DataDirectory)
    {
    }

    public AurisPaths(string? dataDirectory)
    {
        Root = string.IsNullOrWhiteSpace(dataDirectory) ? DefaultRoot : Environment.ExpandEnvironmentVariables(dataDirectory);
    }

    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Auris");

    public string Root { get; }

    public string StateFile => Path.Combine(Root, "state.json");

    public string SettingsFile => Path.Combine(Root, "settings.json");

    public string LogsDirectory => Path.Combine(Root, "logs");
}
