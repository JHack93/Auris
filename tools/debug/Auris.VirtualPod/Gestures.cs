using Auris.VirtualPod.Firmware.Core1;

namespace Auris.VirtualPod;

/// <summary>
/// Gestures as sequences of touch samples on the physical panel, paced at the touch read period like a real finger
/// (docs/pod/05-touch-interaction.md §5.1). Each step waits <see cref="Step.DelayMs"/> before it is sampled.
/// </summary>
public static class Gestures
{
    public readonly record struct Step(int X, int Y, bool Pressed, int DelayMs);

    /// <summary>Down and up at one point, a finger-tap's 60 ms apart.</summary>
    public static IReadOnlyList<Step> Tap((int X, int Y) p) => [new(p.X, p.Y, true, 0), new(p.X, p.Y, false, 60)];

    public static IReadOnlyList<Step> Swipe((int X, int Y) from, (int X, int Y) to, int durationMs, int periodMs)
    {
        var count = Math.Max(2, durationMs / Math.Max(1, periodMs));
        var steps = new List<Step> { new(from.X, from.Y, true, 0) };
        for (var i = 1; i <= count; i++)
        {
            var x = from.X + ((to.X - from.X) * i / count);
            var y = from.Y + ((to.Y - from.Y) * i / count);
            steps.Add(new Step(x, y, true, periodMs));
        }

        steps.Add(new Step(to.X, to.Y, false, periodMs));
        return steps;
    }

    /// <summary>A press on the arc at <paramref name="percent"/>, held briefly, then lifted.</summary>
    public static IReadOnlyList<Step> ArcTap(int percent, int orientation)
    {
        var p = PanelGeometry.ToPhysical(PanelGeometry.ArcPoint(percent), orientation);
        return [new(p.X, p.Y, true, 0), new(p.X, p.Y, false, 60)];
    }

    /// <summary>Along the arc's centre line from one value to another, so the arc's own slew limit is what paces the knob.</summary>
    public static IReadOnlyList<Step> ArcDrag(int from, int to, int durationMs, int periodMs, int orientation)
    {
        var count = Math.Max(2, durationMs / Math.Max(1, periodMs));
        var steps = new List<Step>();
        for (var i = 0; i <= count; i++)
        {
            var percent = from + ((to - from) * i / count);
            var p = PanelGeometry.ToPhysical(PanelGeometry.ArcPoint(percent), orientation);
            steps.Add(new Step(p.X, p.Y, true, i == 0 ? 0 : periodMs));
        }

        var end = PanelGeometry.ToPhysical(PanelGeometry.ArcPoint(to), orientation);
        steps.Add(new Step(end.X, end.Y, false, periodMs));
        return steps;
    }
}
