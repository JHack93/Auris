using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Auris.PodTestBench.Tracing;

/// <summary>The layer an entry was written by, so a failure can be located where it happened.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TraceLayer>))]
public enum TraceLayer
{
    Device,
    Transport,
    Frame,
    Session,
    Check,
    Loader,
    Bench,
}

/// <summary>One trace line. <see cref="TimeMs"/> is milliseconds since the bench started, measured at the point closest to
/// the wire; <see cref="Hex"/> carries the raw bytes when the entry is about bytes.</summary>
public sealed record TraceEntry(long Seq, double TimeMs, TraceLayer Layer, string Kind, string Text, string? Hex = null);

/// <summary>
/// Every layer writes here: a bounded tail in memory and, when attached, a JSONL file flushed per line. Time is read from
/// the injected <see cref="TimeProvider"/>, so a test with a fake clock gets deterministic stamps.
/// </summary>
/// <remarks>
/// Timing is evidence in this tool ("the resync landed 40 ms after ChangeEnd"), so it is stamped when the entry is
/// written, never by whatever reads the trace later: a reader that buffers or polls stamps the time it looked, which
/// once made a healthy Pod look silent (docs/pod/02-usb-transport.md §2.9, harness lessons).
/// </remarks>
public sealed class BenchTrace : IDisposable
{
    private static readonly JsonSerializerOptions FileOptions = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly TimeProvider _time;
    private readonly long _start;
    private readonly int _capacity;
    private readonly Queue<TraceEntry> _tail = new();
    private readonly Lock _gate = new();
    private StreamWriter? _file;
    private long _seq;

    public BenchTrace(TimeProvider time, int capacity = 4096)
    {
        _time = time;
        _start = time.GetTimestamp();
        _capacity = capacity;
    }

    /// <summary>Raised after an entry is stored, on the writer's thread.</summary>
    public event Action<TraceEntry>? Written;

    public TimeProvider Time => _time;

    /// <summary>Milliseconds since the bench started.</summary>
    public double NowMs => _time.GetElapsedTime(_start).TotalMilliseconds;

    public string? FilePath { get; private set; }

    /// <summary>Appends every later entry to <paramref name="path"/> as JSON lines.</summary>
    public void AttachFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var file = new StreamWriter(path, append: true, new UTF8Encoding(false)) { AutoFlush = true };
        lock (_gate)
        {
            _file?.Dispose();
            _file = file;
            FilePath = path;
        }
    }

    public TraceEntry Write(TraceLayer layer, string kind, string text, ReadOnlySpan<byte> bytes = default)
    {
        TraceEntry entry;
        lock (_gate)
        {
            entry = new TraceEntry(++_seq, Math.Round(NowMs, 3), layer, kind, text, bytes.IsEmpty ? null : Convert.ToHexString(bytes));
            _tail.Enqueue(entry);
            while (_tail.Count > _capacity)
            {
                _tail.Dequeue();
            }

            _file?.WriteLine(JsonSerializer.Serialize(entry, FileOptions));
        }

        Written?.Invoke(entry);
        return entry;
    }

    /// <summary>The last <paramref name="count"/> entries, oldest first.</summary>
    public IReadOnlyList<TraceEntry> Tail(int count)
    {
        lock (_gate)
        {
            return _tail.Skip(Math.Max(0, _tail.Count - count)).ToArray();
        }
    }

    public static string Format(TraceEntry e) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{e.TimeMs,10:F3} {e.Layer,-9} {e.Kind,-14} {e.Text}");

    public void Dispose()
    {
        lock (_gate)
        {
            _file?.Dispose();
            _file = null;
        }
    }
}
