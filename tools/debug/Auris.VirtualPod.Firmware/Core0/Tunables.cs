using Auris.Contracts.Protocol;

namespace Auris.VirtualPod.Firmware.Core0;

/// <summary>
/// src/Auris.Pod/src/tunables.c: the link group — protocol timing relative to something on the PC
/// (docs/pod/09-runtime-tunables.md §9). Starts on the contract's defaults; <see cref="TunableSet"/> adopts a pushed set
/// into it, already clamped. Core 0 only.
/// </summary>
public sealed class Tunables
{
    public int ResyncTimeoutMs { get; private set; } = Default(TunableKey.ResyncTimeoutMs);

    public int ServiceStallTimeoutMs { get; private set; } = Default(TunableKey.ServiceStallTimeoutMs);

    public int ResyncGraceMs { get; private set; } = Default(TunableKey.ResyncGraceMs);

    public int BulkReceiveTimeoutMs { get; private set; } = Default(TunableKey.BulkReceiveTimeoutMs);

    public int BulkSendTimeoutMs { get; private set; } = Default(TunableKey.BulkSendTimeoutMs);

    /// <summary><c>pod_tunables_adopt</c>: every link value at once, from the adopted table.</summary>
    public void Adopt(IReadOnlyDictionary<TunableKey, long> values)
    {
        ResyncTimeoutMs = (int)values[TunableKey.ResyncTimeoutMs];
        ServiceStallTimeoutMs = (int)values[TunableKey.ServiceStallTimeoutMs];
        ResyncGraceMs = (int)values[TunableKey.ResyncGraceMs];
        BulkReceiveTimeoutMs = (int)values[TunableKey.BulkReceiveTimeoutMs];
        BulkSendTimeoutMs = (int)values[TunableKey.BulkSendTimeoutMs];
    }

    internal static int Default(TunableKey key) => (int)TunableCatalog.All.First(d => d.Key == key).Default;
}
