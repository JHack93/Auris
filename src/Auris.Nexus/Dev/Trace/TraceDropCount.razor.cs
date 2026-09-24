#if AURIS_DEV_TOOLS
using Auris.Nexus.Trace;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components.Trace;

public partial class TraceDropCount
{
    [Inject] private TraceController Trace { get; set; } = default!;

    protected override void OnInitialized() => Subscribe(h => Trace.Log.Changed += h, h => Trace.Log.Changed -= h);
}
#endif
