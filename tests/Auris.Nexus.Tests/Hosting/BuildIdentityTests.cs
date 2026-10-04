using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Hosting;
using Auris.Nexus.Settings;

namespace Auris.Nexus.Tests.Hosting;

/// <summary>
/// docs/nexus/03-lifecycle.md §3.6: a Debug build takes its own name for everything an installed Nexus also uses, and
/// the other two configurations keep the shipped names. The test project is built in the same configuration as Nexus,
/// so each configuration's test run checks its own side of the split.
/// </summary>
public class BuildIdentityTests
{
    [Fact]
    public void TheDefaultPipe_IsTheDevelopmentServiceInDebug_AndTheInstalledOneOtherwise()
    {
        var expected = BuildIdentity.IsDebug ? PipeProtocol.DevelopmentPipeName : PipeProtocol.DefaultPipeName;

        Assert.Equal(expected, new NexusClientOptions().PipeName);
    }

    [Fact]
    public void TheLocalFolder_IsSeparateInDebug()
    {
        var folder = Path.GetFileName(Path.GetDirectoryName(LocalSettingsStore.DefaultFilePath));

        Assert.Equal(BuildIdentity.IsDebug ? "Nexus.Debug" : "Nexus", folder);
    }

    [Fact]
    public void OnlyDebug_SkipsTheServiceCheckByDefault()
    {
#if DEBUG
        Assert.True(BuildIdentity.SkipServiceStartByDefault);
#else
        Assert.False(BuildIdentity.SkipServiceStartByDefault);
#endif
    }
}
