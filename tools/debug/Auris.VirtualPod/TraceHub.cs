using System.Text.Json;
using Auris.VirtualPod.Firmware;

namespace Auris.VirtualPod;

/// <summary>
/// Where every trace entry goes: a bounded in-memory tail for <c>trace</c> queries, an optional JSONL file for after the
/// fact, and live subscribers (the console, <c>watch</c> clients). Time is milliseconds since this Virtual Pod started,
/// so entries from two boots of the same process stay ordered.
/// </summary>
public sealed class TraceHub : IPodTrace, IDisposable
{
    private const int TailCapacity = 5000;

    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly Queue<TraceEntry> _tail = new(TailCapacity);
    private readonly Lock _gate = new();
    private readonly StreamWriter? _file;

    public TraceHub(string? filePath)
    {
        if (filePath is null)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        _file = new StreamWriter(filePath, append: false) { AutoFlush = true };
    }

    public event Action<TraceEntry>? Written;

    public void Write(TraceSource source, string kind, string text)
    {
        var entry = new TraceEntry(_clock.ElapsedMilliseconds, source, kind, text);
        lock (_gate)
        {
            if (_tail.Count == TailCapacity)
            {
                _tail.Dequeue();
            }

            _tail.Enqueue(entry);
            _file?.WriteLine(JsonSerializer.Serialize(entry, Json.Options));
        }

        Written?.Invoke(entry);
    }

    public IReadOnlyList<TraceEntry> Last(int count)
    {
        lock (_gate)
        {
            return _tail.Skip(Math.Max(0, _tail.Count - count)).ToList();
        }
    }

    public void Dispose() => _file?.Dispose();

    public static string Format(TraceEntry e) => $"{e.TimeMs,9} {e.Source,-5} {e.Kind,-16} {e.Text}";
}
