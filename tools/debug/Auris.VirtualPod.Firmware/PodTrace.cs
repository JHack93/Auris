namespace Auris.VirtualPod.Firmware;

/// <summary>Which side of the emulated device an entry comes from.</summary>
public enum TraceSource
{
    Core0,
    Core1,
    Bus,
    Host,
}

/// <summary>One trace entry: what the firmware did, when (ms since boot), on which core.</summary>
public sealed record TraceEntry(long TimeMs, TraceSource Source, string Kind, string Text);

/// <summary>
/// The emulator's instrumentation: the real firmware's only window is the debug screen, while this sees every frame,
/// publish and intent. Implementations must be thread-safe; both cores write to it.
/// </summary>
public interface IPodTrace
{
    void Write(TraceSource source, string kind, string text);
}

public sealed class NullPodTrace : IPodTrace
{
    public static readonly NullPodTrace Instance = new();

    public void Write(TraceSource source, string kind, string text)
    {
    }
}
