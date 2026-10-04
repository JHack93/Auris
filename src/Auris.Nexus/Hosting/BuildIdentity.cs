using Auris.Contracts.Pipe;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Which side of the Debug / installed split this binary is on (docs/nexus/03-lifecycle.md §3.6). A Debug build takes
/// its own name for every resource an installed Nexus also uses — the pipe it connects to, its single-instance
/// handles, its local folder — so it can be run and debugged while a release is installed and running, instead of
/// handing itself over to that release or overwriting its files. Dev-Release and Release keep the shipped names.
/// </summary>
public static class BuildIdentity
{
#if DEBUG
    public static readonly bool IsDebug = true;
#else
    public static readonly bool IsDebug = false;
#endif

    /// <summary>A Debug Nexus talks to a Development-environment Service, which is what `dotnet run` starts.</summary>
    public static string DefaultPipeName => IsDebug ? PipeProtocol.DevelopmentPipeName : PipeProtocol.DefaultPipeName;

    /// <summary>Appended to the single-instance handle names and the local folder name.</summary>
    public static string InstanceSuffix => IsDebug ? ".Debug" : "";

    /// <summary>
    /// Everything this build keeps on disk lives under here (docs/nexus/10-settings-logs.md §10): settings, UI state, logs and WebView2's own profile,
    /// so a Debug run never touches an installed Nexus's files and uninstalling removes all of it.
    /// </summary>
    public static string LocalFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Auris", "Nexus" + InstanceSuffix);

    /// <summary>
    /// A Debug build skips the "is AurisService running?" step by default: the Service it pairs with is started from
    /// the IDE and never registered with the SCM, so checking the installed one would test the wrong process.
    /// </summary>
    public static bool SkipServiceStartByDefault => IsDebug;
}
