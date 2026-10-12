using Auris.Contracts.Protocol;

namespace Auris.VirtualPod.Firmware.Core1;

/// <summary>
/// src/Auris.Pod/src/ui/input_tunables.c: the input group — calibration of this panel and this hardware
/// (docs/pod/09-runtime-tunables.md §9). Core 1 reads <see cref="Current"/> as it runs; Core 0 publishes a whole new set
/// (<see cref="Publish"/>), which Core 1 takes between ticks (<see cref="TakeUpdate"/>), as the seqlock mailbox does.
/// </summary>
public sealed class InputTunables
{
    private InputTunableValues? _published;

    /// <summary>Core 1's live values, starting on the contract's defaults.</summary>
    public InputTunableValues Current { get; private set; } = InputTunableValues.Defaults;

    public int TickMs => Current.TickMs;
    public int ReadPeriodMs => Current.ReadPeriodMs;
    public int MoveCancelPx => Current.MoveCancelPx;
    public int ArcGapToleranceDeg => Current.ArcGapToleranceDeg;
    public int ArcChangeRate => Current.ArcChangeRate;
    public int ContactConfirmMs => Current.ContactConfirmMs;
    public int SlideCommitPct => Current.SlideCommitPct;
    public int SlideFlingPxS => Current.SlideFlingPxS;
    public int SlideSettlePxS => Current.SlideSettlePxS;
    public int ScrollFlingMinPxS => Current.ScrollFlingMinPxS;
    public int ScrollDecelPxS2 => Current.ScrollDecelPxS2;

    /// <summary><c>input_tunables_publish</c>, Core 0: latest wins.</summary>
    public void Publish(InputTunableValues values) => Volatile.Write(ref _published, values);

    /// <summary><c>input_tunables_take_update</c>, Core 1: true when a new set was adopted.</summary>
    public bool TakeUpdate()
    {
        var published = Interlocked.Exchange(ref _published, null);
        if (published is null)
        {
            return false;
        }

        Current = published;
        return true;
    }
}

/// <summary><c>input_tunables_t</c>.</summary>
public sealed record InputTunableValues(
    int TickMs,
    int ReadPeriodMs,
    int MoveCancelPx,
    int ArcGapToleranceDeg,
    int ArcChangeRate,
    int ContactConfirmMs,
    int SlideCommitPct,
    int SlideFlingPxS,
    int SlideSettlePxS,
    int ScrollFlingMinPxS,
    int ScrollDecelPxS2)
{
    public static readonly InputTunableValues Defaults = From(TunableCatalog.All.ToDictionary(d => d.Key, d => d.Default));

    /// <summary>The input group's values out of the adopted table.</summary>
    public static InputTunableValues From(IReadOnlyDictionary<TunableKey, long> v) => new(
        (int)v[TunableKey.TickMs],
        (int)v[TunableKey.ReadPeriodMs],
        (int)v[TunableKey.MoveCancelPx],
        (int)v[TunableKey.ArcGapToleranceDeg],
        (int)v[TunableKey.ArcChangeRate],
        (int)v[TunableKey.ContactConfirmMs],
        (int)v[TunableKey.SlideCommitPct],
        (int)v[TunableKey.SlideFlingPxS],
        (int)v[TunableKey.SlideSettlePxS],
        (int)v[TunableKey.ScrollFlingMinPxS],
        (int)v[TunableKey.ScrollDecelPxS2]);
}
