namespace Auris.PodTestBench.Suite;

/// <summary>
/// A finger on the Pod's panel, where one can be simulated: a Virtual Pod's touch input. An injection cannot stand in
/// for it where timing matters — the firmware replays an injection as a whole bracket in one instant
/// (docs/pod/02-usb-transport.md §2.7), so nothing can land inside it. On a real Pod a person does the gesture when the
/// scenario asks (<see cref="ScenarioContext.DragAsync"/>).
/// </summary>
public interface IPodHand
{
    /// <summary>Drags the volume arc from one percent to another over <paramref name="durationMs"/>, at the touch read pace; returns once released.</summary>
    Task DragVolumeAsync(int fromPercent, int toPercent, int durationMs);
}
