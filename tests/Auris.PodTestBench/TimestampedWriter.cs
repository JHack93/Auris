using System.Diagnostics;
using System.Text;

namespace Auris.PodTestBench;

/// <summary>
/// Prefixes every output line with elapsed time since start, measured here rather than by whatever
/// drives the bench.
/// </summary>
/// <remarks>
/// Timing is evidence in duplex testing — "the Pod emitted nothing for N seconds", "the resync
/// landed 40 ms after ChangeEnd" — so it has to be recorded at the point closest to the wire. Two
/// harness-side traps made that necessary rather than nice: .NET block-buffers stdout when it is
/// redirected, collapsing a session into one flush at exit, and a PowerShell driver reading the
/// child asynchronously only processes those events when its own runspace is idle, so every line
/// read during a sleep gets stamped with the time the sleep ended. Both produced readings that
/// looked like the Pod had gone silent.
/// </remarks>
public sealed class TimestampedWriter(TextWriter inner) : TextWriter
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _atLineStart = true;

    public override Encoding Encoding => inner.Encoding;

    public override void Write(char value)
    {
        if (_atLineStart && value != '\n')
        {
            inner.Write($"[{_clock.Elapsed.TotalSeconds,7:F3}s] ");
            _atLineStart = false;
        }

        inner.Write(value);

        if (value == '\n')
        {
            _atLineStart = true;
            inner.Flush();
        }
    }

    public override void Write(string? value)
    {
        if (value is null)
        {
            return;
        }

        foreach (var c in value)
        {
            Write(c);
        }
    }

    public override void Flush() => inner.Flush();
}
