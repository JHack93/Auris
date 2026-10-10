using Auris.Contracts.Pipe;
using Microsoft.AspNetCore.Components;
using PodBuildType = Auris.Contracts.Protocol.PodBuildType;
using PodBuildTypes = Auris.Contracts.Protocol.PodBuildTypes;

namespace Auris.Nexus.Components;

public partial class BuildTag
{
    [Parameter] public bool Developer { get; set; }

    /// <summary>Whether <paramref name="pod"/> runs the developer build; one whose build is not known counts as standard (docs/root/05-interoperability.md §5.7).</summary>
    public static bool RunsDeveloper(PodInfo pod) => PodBuildTypes.HasDevTools(pod.BuildType ?? PodBuildType.Release);
}
