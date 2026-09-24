#if AURIS_DEV_TOOLS
using Auris.Contracts.Pipe;
using Auris.Nexus.Trace;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components.Trace;

public partial class TraceLevelPicker
{
    [Inject] private TraceController Trace { get; set; } = default!;

    protected override void OnInitialized() => Subscribe(h => Trace.Changed += h, h => Trace.Changed -= h);

    private Task ChangeLevelAsync(TraceLevel level) => Trace.SubscribeAsync(Trace.Serial, level);
}
#endif
