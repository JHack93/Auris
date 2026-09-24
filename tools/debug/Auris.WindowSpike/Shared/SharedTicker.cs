namespace Auris.WindowSpike.Shared;

/// <summary>
/// Stands in for NexusClient / the trace buffer: one instance per process, mutated from any thread, observed by every
/// window. If a value bumped in window A appears in window B without a reload, the two share state.
/// </summary>
public sealed class SharedTicker : IDisposable
{
    private readonly Timer _timer;
    private int _value;

    public SharedTicker() => _timer = new Timer(_ => Bump("timer"), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

    public int Value => _value;

    public string LastSource { get; private set; } = "-";

    public event Action? Changed;

    public void Bump(string source)
    {
        Interlocked.Increment(ref _value);
        LastSource = source;
        Changed?.Invoke();
    }

    public void Dispose() => _timer.Dispose();
}

/// <summary>What a window is, so the panel can say which one it is and offer host-specific actions.</summary>
public sealed class WindowContext
{
    public string Name { get; set; } = "?";

    public string Host { get; set; } = "?";

    public Func<Task>? OpenSecondWindow { get; set; }

    public Func<Task>? CloseThisWindow { get; set; }
}
