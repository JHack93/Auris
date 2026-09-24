#if AURIS_DEV_TOOLS
using Auris.Nexus.State;
using Auris.Nexus.Trace;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components.Trace;

public partial class TraceTargetPicker
{
    [Inject] private TraceController Trace { get; set; } = default!;

    [Inject] private NexusState State { get; set; } = default!;

    protected override void OnInitialized()
    {
        Subscribe(h => Trace.Changed += h, h => Trace.Changed -= h);
        Subscribe(h => State.Changed += h, h => State.Changed -= h);
    }

    private Task ChangeTargetAsync(string? serial) =>
        Trace.SubscribeAsync(string.IsNullOrEmpty(serial) ? null : serial, Trace.Level);
}
#endif
