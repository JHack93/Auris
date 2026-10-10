namespace Auris.VirtualPod.Firmware.Core1;

/// <summary>
/// src/Auris.Pod/src/ui/input_tunables.c: the POD-OWNED calibration — how the Pod feels rather than what it does
/// (docs/pod/09-runtime-tunables.md §9). RAM only, clamped setters, defaults as measured on hardware 2026-09-20.
/// </summary>
public sealed class InputTunables
{
    public int TickMs { get; private set; } = 2;
    public int ReadPeriodMs { get; private set; } = 5;
    public int MoveCancelPx { get; private set; } = 40;
    public int ArcGapToleranceDeg { get; private set; } = 12;
    public int ArcChangeRate { get; private set; } = 3600;
    public int ContactConfirmMs { get; private set; } = 100;
    public int SlideCommitPct { get; private set; } = 25;
    public int SlideFlingPxS { get; private set; } = 300;
    public int SlideSettlePxS { get; private set; } = 2000;
    public int ScrollFlingMinPxS { get; private set; } = 300;
    public int ScrollDecelPxS2 { get; private set; } = 1500;

    public int SetTickMs(int v) => TickMs = Math.Clamp(v, 1, 20);
    public int SetReadPeriodMs(int v) => ReadPeriodMs = Math.Clamp(v, 1, 50);
    public int SetMoveCancelPx(int v) => MoveCancelPx = Math.Clamp(v, 8, 200);
    public int SetArcGapToleranceDeg(int v) => ArcGapToleranceDeg = Math.Clamp(v, 0, 44);
    public int SetArcChangeRate(int v) => ArcChangeRate = Math.Clamp(v, 90, 20000);
    public int SetContactConfirmMs(int v) => ContactConfirmMs = Math.Clamp(v, 20, 2000);
    public int SetSlideCommitPct(int v) => SlideCommitPct = Math.Clamp(v, 5, 95);
    public int SetSlideFlingPxS(int v) => SlideFlingPxS = Math.Clamp(v, 100, 5000);
    public int SetSlideSettlePxS(int v) => SlideSettlePxS = Math.Clamp(v, 300, 10000);
    public int SetScrollFlingMinPxS(int v) => ScrollFlingMinPxS = Math.Clamp(v, 50, 5000);
    public int SetScrollDecelPxS2(int v) => ScrollDecelPxS2 = Math.Clamp(v, 500, 20000);
}
