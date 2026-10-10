namespace Auris.VirtualPod.Firmware.Core0;

/// <summary>
/// src/Auris.Pod/src/tunables.c: the SERVICE-OWNED protocol timing (docs/pod/09-runtime-tunables.md §9). Setters clamp
/// rather than reject and return the value adopted.
/// </summary>
public sealed class Tunables
{
    private const int MinTimeoutMs = 200;
    private const int MaxTimeoutMs = 10000;

    /// <summary>The long wait, used only when the Pod's own ChangeEnd never left its TX queue.</summary>
    public int ResyncTimeoutMs { get; private set; } = 2000;

    /// <summary>How long a frame may sit in flight before the Pod concludes nobody is reading it.</summary>
    public int ServiceStallTimeoutMs { get; private set; } = 1000;

    /// <summary>The short wait for something owed immediately, counted from delivery.</summary>
    public int ResyncGraceMs { get; private set; } = 400;

    public int SetResyncTimeoutMs(int value) => ResyncTimeoutMs = Math.Clamp(value, MinTimeoutMs, MaxTimeoutMs);

    public int SetServiceStallTimeoutMs(int value) => ServiceStallTimeoutMs = Math.Clamp(value, MinTimeoutMs, MaxTimeoutMs);

    public int SetResyncGraceMs(int value) => ResyncGraceMs = Math.Clamp(value, MinTimeoutMs, MaxTimeoutMs);
}
