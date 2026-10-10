using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class OperationProgressBar
{
    [Parameter, EditorRequired] public OperationProgress Progress { get; set; } = default!;

    private string Label => T[Progress.Label.Key, Progress.Label.Args];
}
