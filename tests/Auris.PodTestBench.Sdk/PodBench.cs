using System.Text.Json.Nodes;
using Auris.Contracts.Protocol;
using Auris.PodTestBench.Checks;
using Auris.PodTestBench.Observation;
using Auris.PodTestBench.Protocol;
using Auris.PodTestBench.Session;
using Auris.PodTestBench.Shaping;
using Auris.PodTestBench.Tracing;
using Auris.PodTestBench.Transport;

namespace Auris.PodTestBench;

/// <summary>How a send ended: the frames that went out (none when dropped or held), and why.</summary>
public sealed record SendResult(string Status, IReadOnlyList<FrameRecord> Frames)
{
    public JsonObject ToJson() => new()
    {
        ["status"] = Status,
        ["frames"] = new JsonArray(Frames.Select(f => (JsonNode?)f.ToJson()).ToArray()),
    };
}

/// <summary>
/// The bench: one Pod's transport, with every layer above it — frames, the session tracker, the opt-in invariant
/// checker, the outbound shaper — reporting into one trace and one state document. It decides nothing on its own: it
/// sends what it is asked to, reads while it is asked to, and records everything.
/// </summary>
/// <remarks>
/// Every action returns when it is done: a send after the transfer completed (and after its delay, when shaped), a
/// stop-reading after the pending read was cancelled. Waits are event-driven — re-checked on every change, never on a
/// timer (root CLAUDE.md §4.1) — and their timeout errors say what was actually there.
/// </remarks>
public sealed class PodBench : IAsyncDisposable
{
    private const int FrameHistory = 20_000;

    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly LinkedList<FrameRecord> _frames = new();
    private readonly Dictionary<byte, Reader> _readers = [];
    private readonly List<(string Name, Func<JsonNode?> Provider)> _sections = [];
    private readonly bool _ownsTrace;
    private IBenchTransport? _transport;
    private bool _checksEnabled;
    private long _frameSeq;
    private string? _closedReason;

    public PodBench(TimeProvider? time = null, BenchTrace? trace = null)
    {
        Time = time ?? TimeProvider.System;
        _ownsTrace = trace is null;
        Trace = trace ?? new BenchTrace(Time);
        Checker.Violated += v => Trace.Write(TraceLayer.Check, "violation", $"{v.Rule}: {v.Text}");
    }

    /// <summary>Anything observable changed. Raised on whichever thread changed it, outside the bench's lock.</summary>
    public event Action? Changed;

    /// <summary>A frame was recorded, in wire order.</summary>
    public event Action<FrameRecord>? FrameObserved;

    /// <summary>A transport was attached and its reads started; raised on the attaching thread.</summary>
    public event Action<IBenchTransport>? Attached;

    public TimeProvider Time { get; }

    public BenchTrace Trace { get; }

    public SessionTracker Session { get; } = new();

    public InvariantChecker Checker { get; } = new();

    public OutboundShaper Shaper { get; } = new();

    public IBenchTransport? Transport => _transport;

    /// <summary>The sequence number of the last recorded frame; a wait for frames "from now" starts after it.</summary>
    public long Cursor
    {
        get { lock (_gate) { return _frameSeq; } }
    }

    // ---------------------------------------------------------------- transport

    /// <summary>Takes ownership of an opened transport and, unless told otherwise, starts reading its Control IN pipe.</summary>
    public async Task AttachAsync(IBenchTransport transport, bool startReading = true)
    {
        if (_transport is not null)
        {
            await DetachAsync("replaced by another transport");
        }

        lock (_gate)
        {
            _transport = transport;
            _closedReason = null;
            Session.OnTransportOpened();
        }

        var id = transport.Identity;
        Trace.Write(TraceLayer.Transport, "open",
            $"{transport.Kind} {transport.Path}: VID 0x{id.VendorId:X4} PID 0x{id.ProductId:X4} serial {id.Serial}; pipes {string.Join(", ", transport.Pipes)}");
        if (!PodIdentityPolicy.IsAurisPod(in id, out var rejection))
        {
            Trace.Write(TraceLayer.Transport, "identity", $"warning: {rejection}");
        }

        _ = transport.Closed.ContinueWith(_ => OnTransportClosed(transport), TaskScheduler.Default);
        if (startReading)
        {
            StartReading(transport.ControlIn);
        }

        RaiseChanged();
        Attached?.Invoke(transport);
    }

    /// <summary>Stops reading and closes the transport.</summary>
    public async Task DetachAsync(string reason = "closed by the bench")
    {
        var transport = _transport;
        if (transport is null)
        {
            return;
        }

        foreach (var pipe in ReadingPipes())
        {
            await StopReadingAsync(pipe);
        }

        lock (_gate)
        {
            _closedReason ??= reason;
        }

        await transport.DisposeAsync();
        OnTransportClosed(transport);
    }

    private void OnTransportClosed(IBenchTransport transport)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_transport, transport))
            {
                return;
            }

            _transport = null;
            _closedReason ??= transport.ClosedReason ?? "the transport went away";
            Session.OnTransportClosed();
            _readers.Clear();
        }

        Trace.Write(TraceLayer.Transport, "closed", _closedReason ?? "");
        RaiseChanged();

        // A transport that closed by itself (unplugged, released to Windows) still holds its registrations and buffers.
        _ = transport.DisposeAsync().AsTask();
    }

    private IBenchTransport RequireTransport() =>
        _transport ?? throw new BenchException(_closedReason is null ? "no Pod is open" : $"no Pod is open ({_closedReason})");

    // ---------------------------------------------------------------- reading

    public IReadOnlyList<byte> ReadingPipes()
    {
        lock (_gate)
        {
            return _readers.Keys.ToArray();
        }
    }

    /// <summary>Starts posting reads on <paramref name="pipe"/>. Reading the Control IN pipe is what lets the Pod's transfers complete.</summary>
    public void StartReading(byte pipe)
    {
        var transport = RequireTransport();
        if (!transport.Pipes.Any(p => p.Address == pipe && p.IsIn))
        {
            throw new BenchException($"0x{pipe:X2} is not an IN pipe of this Pod; its pipes are {string.Join(", ", transport.Pipes)}");
        }

        Reader reader;
        lock (_gate)
        {
            if (_readers.ContainsKey(pipe))
            {
                return;
            }

            reader = new Reader(pipe);
            _readers[pipe] = reader;
        }

        reader.Loop = Task.Run(() => ReadLoopAsync(transport, reader));
        Trace.Write(TraceLayer.Transport, "read", $"reading pipe 0x{pipe:X2}");
        RaiseChanged();
    }

    /// <summary>
    /// Stops reading <paramref name="pipe"/> and returns once its pending read is cancelled. On the Control IN pipe of a
    /// real Pod this is a Service that stopped reading: no IN token, so the Pod's frame stays in flight and its stall
    /// clock runs (docs/pod/02-usb-transport.md §2.7).
    /// </summary>
    public async Task StopReadingAsync(byte pipe)
    {
        Reader? reader;
        lock (_gate)
        {
            _readers.Remove(pipe, out reader);
        }

        if (reader is null)
        {
            return;
        }

        await reader.Stop.CancelAsync();
        if (reader.Loop is { } loop)
        {
            await loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        Trace.Write(TraceLayer.Transport, "read", $"stopped reading pipe 0x{pipe:X2}");
        RaiseChanged();
    }

    private async Task ReadLoopAsync(IBenchTransport transport, Reader reader)
    {
        var buffer = new byte[512];
        while (!reader.Stop.IsCancellationRequested)
        {
            int read;
            try
            {
                read = await transport.ReadAsync(reader.Pipe, buffer, reader.Stop.Token);
            }
            catch (OperationCanceledException)
            {
                // Our own stop ends the loop; an abort from elsewhere (AbortPipe) only ends that one read.
                continue;
            }
            catch (Exception ex) when (ex is IOException or BenchException)
            {
                // Not retried: an error that repeats would spin. Reading resumes when asked again.
                lock (_gate)
                {
                    if (_readers.TryGetValue(reader.Pipe, out var current) && current == reader)
                    {
                        _readers.Remove(reader.Pipe);
                    }
                }

                Trace.Write(TraceLayer.Transport, "read-error", $"pipe 0x{reader.Pipe:X2}: {ex.Message}; stopped reading it");
                RaiseChanged();
                return;
            }

            if (read == 0)
            {
                return; // the transport went away; Closed reports it
            }

            var transfer = buffer.AsSpan(0, read);
            if (reader.Pipe == transport.ControlIn)
            {
                var frames = FrameSplitter.Split(transfer);
                if (frames.Count > 1)
                {
                    Trace.Write(TraceLayer.Transport, "coalesced", $"one transfer carried {frames.Count} frames", transfer);
                }

                foreach (var frame in frames)
                {
                    Record(FrameDirection.In, frame);
                }
            }
            else
            {
                Trace.Write(TraceLayer.Transport, "rx", $"pipe 0x{reader.Pipe:X2}: {read} bytes", transfer);
                RaiseChanged();
            }
        }
    }

    // ---------------------------------------------------------------- sending

    /// <summary>Sends one catalog message built from field text (see <see cref="MessageCatalog.Encode"/>), through the shaper.</summary>
    public Task<SendResult> SendAsync(string message, IReadOnlyDictionary<string, string>? fields = null, CancellationToken cancellationToken = default)
    {
        var bytes = MessageCatalog.Encode(message, fields ?? new Dictionary<string, string>());
        return SendFrameAsync(bytes, cancellationToken);
    }

    public Task<SendResult> SendAsync<T>(T message, CancellationToken cancellationToken = default)
        where T : unmanaged, IControlMessage =>
        SendFrameAsync(ControlFrame.Encode(in message), cancellationToken);

    /// <summary>Sends one frame, any bytes, through the shaper; malformed frames go out as they are.</summary>
    public async Task<SendResult> SendFrameAsync(byte[] frame, CancellationToken cancellationToken = default)
    {
        var transport = RequireTransport();
        var name = MessageCatalog.Decode(frame).Name;
        IReadOnlyList<Emission> emissions;
        lock (_gate)
        {
            emissions = Shaper.Apply(frame, name);
        }

        if (emissions.Count == 0)
        {
            var held = Shaper.Holding;
            Trace.Write(TraceLayer.Frame, held ? "held" : "dropped", $"{name} {(held ? "held until the next frame" : "dropped by the shaper")}", frame);
            RaiseChanged();
            return new SendResult(held ? "held" : "dropped", []);
        }

        var sent = new List<FrameRecord>();
        foreach (var emission in emissions)
        {
            if (emission.DelayMs > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(emission.DelayMs), Time, cancellationToken);
            }

            if (emission.Note is not null)
            {
                Trace.Write(TraceLayer.Frame, "shaped", $"{emission.Name}: {emission.Note}");
            }

            sent.Add(await WriteRecordedAsync(transport, transport.ControlOut, [emission.Bytes], cancellationToken));
        }

        return new SendResult(emissions.Any(e => e.DelayMs > 0) ? "delayed" : sent.Count > 1 ? "duplicated" : "sent", sent);
    }

    /// <summary>Several frames in one transfer, as a host may send (docs/service/16-pod-protocol.md §16.1); bypasses the shaper.</summary>
    public async Task<SendResult> SendCoalescedAsync(IReadOnlyList<byte[]> frames, CancellationToken cancellationToken = default)
    {
        var transport = RequireTransport();
        var record = await WriteRecordedAsync(transport, transport.ControlOut, frames, cancellationToken);
        return new SendResult("sent", Recent(record.Seq - frames.Count + 1));
    }

    /// <summary>Exactly these bytes on any OUT pipe, bypassing the shaper. On the Control OUT pipe they are also recorded as frames.</summary>
    public async Task<SendResult> SendRawAsync(byte pipe, byte[] bytes, CancellationToken cancellationToken = default)
    {
        var transport = RequireTransport();
        if (!transport.Pipes.Any(p => p.Address == pipe && !p.IsIn))
        {
            throw new BenchException($"0x{pipe:X2} is not an OUT pipe of this Pod; its pipes are {string.Join(", ", transport.Pipes)}");
        }

        if (pipe == transport.ControlOut)
        {
            var split = FrameSplitter.Split(bytes);
            var last = await WriteRecordedAsync(transport, pipe, split, cancellationToken);
            return new SendResult("sent", Recent(last.Seq - split.Count + 1));
        }

        await Write(transport, pipe, bytes, cancellationToken);
        Trace.Write(TraceLayer.Transport, "tx", $"pipe 0x{pipe:X2}: {bytes.Length} bytes", bytes);
        RaiseChanged();
        return new SendResult("sent", []);
    }

    /// <summary>Records <paramref name="frames"/> as outbound, then writes them as one transfer; returns the last record.</summary>
    private async Task<FrameRecord> WriteRecordedAsync(IBenchTransport transport, byte pipe, IReadOnlyList<byte[]> frames, CancellationToken cancellationToken)
    {
        // Recorded before the write: the Pod can answer before the write's completion is seen.
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            FrameRecord? last = null;
            foreach (var frame in frames)
            {
                last = Record(FrameDirection.Out, frame);
            }

            await Write(transport, pipe, frames.Count == 1 ? frames[0] : frames.SelectMany(f => f).ToArray(), cancellationToken);
            return last!;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task Write(IBenchTransport transport, byte pipe, byte[] bytes, CancellationToken cancellationToken)
    {
        try
        {
            await transport.WriteAsync(pipe, bytes, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException and not TransportClosedException)
        {
            Trace.Write(TraceLayer.Transport, "write-error", ex.Message, bytes);
            throw new BenchException($"the write on pipe 0x{pipe:X2} failed: {ex.Message}", ex);
        }
        catch (TransportClosedException ex)
        {
            Trace.Write(TraceLayer.Transport, "write-error", ex.Message, bytes);
            throw new BenchException(ex.Message, ex);
        }
    }

    /// <summary>A control transfer on endpoint 0 (real Pods only); returns the data stage read or written.</summary>
    public async Task<byte[]> ControlTransferAsync(UsbSetupPacket setup, byte[]? dataOut = null, CancellationToken cancellationToken = default)
    {
        var transport = RequireTransport();
        var buffer = setup.IsIn ? new byte[setup.Length] : dataOut ?? [];
        int moved;
        try
        {
            moved = await transport.ControlTransferAsync(setup, buffer, cancellationToken);
        }
        catch (IOException ex)
        {
            Trace.Write(TraceLayer.Transport, "control", $"{setup} failed: {ex.Message}");
            throw new BenchException(ex.Message, ex);
        }

        var data = buffer[..moved];
        Trace.Write(TraceLayer.Transport, "control", $"{setup}: {moved} bytes", data);
        return data;
    }

    // ---------------------------------------------------------------- frames and checks

    private FrameRecord Record(FrameDirection direction, byte[] bytes)
    {
        FrameRecord record;
        lock (_gate)
        {
            record = new FrameRecord(++_frameSeq, Math.Round(Trace.NowMs, 3), direction, bytes, MessageCatalog.Decode(bytes));
            _frames.AddLast(record);
            if (_frames.Count > FrameHistory)
            {
                _frames.RemoveFirst();
            }

            Session.Observe(record);
            if (_checksEnabled)
            {
                Checker.Observe(record);
            }
        }

        Trace.Write(TraceLayer.Frame, direction == FrameDirection.In ? "in" : "out", record.Decoded.Text, bytes);
        FrameObserved?.Invoke(record);
        RaiseChanged();
        return record;
    }

    /// <summary>Recorded frames after <paramref name="afterSeq"/>, oldest first, at most <paramref name="count"/> of the newest.</summary>
    public IReadOnlyList<FrameRecord> Frames(long afterSeq = 0, int count = int.MaxValue)
    {
        lock (_gate)
        {
            var frames = _frames.Where(f => f.Seq > afterSeq).ToList();
            return frames.Skip(Math.Max(0, frames.Count - count)).ToList();
        }
    }

    private IReadOnlyList<FrameRecord> Recent(long fromSeq) => Frames(fromSeq - 1);

    /// <summary>
    /// Switches the invariant checker on or off. Switched on mid-session, it starts from what the session tracker knows,
    /// so a session already under way is not judged as if it had no handshake.
    /// </summary>
    public void EnableChecks(bool enabled)
    {
        lock (_gate)
        {
            if (enabled && !_checksEnabled)
            {
                Checker.Prime(Session.HandshakeAtMs is not null, Session.Controllable, Session.BracketOpen);
            }

            _checksEnabled = enabled;
        }

        Trace.Write(TraceLayer.Check, "checks", enabled ? "invariant checks on" : "invariant checks off");
        RaiseChanged();
    }

    public bool ChecksEnabled
    {
        get { lock (_gate) { return _checksEnabled; } }
    }

    // ---------------------------------------------------------------- observation

    /// <summary>
    /// Adds a part of the state document owned by another module (the Service helper, the device watcher), so one
    /// document — and one <see cref="WaitAsync"/> — covers every layer. The module calls <see cref="NotifyChanged"/>
    /// when its part changes.
    /// </summary>
    public void AddStateSection(string name, Func<JsonNode?> provider)
    {
        lock (_gate)
        {
            _sections.Add((name, provider));
        }
    }

    /// <summary>Re-checks every pending wait: a module's part of the state changed.</summary>
    public void NotifyChanged() => RaiseChanged();

    /// <summary>Everything the bench knows, as one document.</summary>
    public JsonObject State()
    {
        var state = CoreState();
        (string Name, Func<JsonNode?> Provider)[] sections;
        lock (_gate)
        {
            sections = [.. _sections];
        }

        // Outside the bench's lock: a module takes its own.
        foreach (var (name, provider) in sections)
        {
            state[name] = provider();
        }

        return state;
    }

    private JsonObject CoreState()
    {
        lock (_gate)
        {
            var transport = _transport;
            return new JsonObject
            {
                ["t"] = Math.Round(Trace.NowMs, 3),
                ["transport"] = transport is null
                    ? new JsonObject { ["open"] = false, ["closedReason"] = _closedReason }
                    : new JsonObject
                    {
                        ["open"] = true,
                        ["kind"] = transport.Kind,
                        ["path"] = transport.Path,
                        ["vid"] = $"0x{transport.Identity.VendorId:X4}",
                        ["pid"] = $"0x{transport.Identity.ProductId:X4}",
                        ["serial"] = transport.Identity.Serial,
                        ["capabilities"] = transport.Capabilities.ToString().Replace(", ", "|"),
                        ["pipes"] = new JsonArray(transport.Pipes.Select(p => (JsonNode?)p.ToString()).ToArray()),
                        ["controlIn"] = $"0x{transport.ControlIn:X2}",
                        ["controlOut"] = $"0x{transport.ControlOut:X2}",
                        ["reading"] = new JsonArray(_readers.Keys.Order().Select(p => (JsonNode?)$"0x{p:X2}").ToArray()),
                        ["readingControl"] = _readers.ContainsKey(transport.ControlIn),
                    },
                ["session"] = Session.ToJson(),
                ["checks"] = _checksEnabled ? Checker.ToJson() : new JsonObject { ["enabled"] = false },
                ["shaper"] = Shaper.ToJson(),
                ["frames"] = new JsonObject
                {
                    ["last"] = _frameSeq,
                    ["lastIn"] = _frames.LastOrDefault(f => f.Direction == FrameDirection.In)?.ToJson(),
                    ["lastOut"] = _frames.LastOrDefault(f => f.Direction == FrameDirection.Out)?.ToJson(),
                },
                ["trace"] = new JsonObject { ["file"] = Trace.FilePath },
            };
        }
    }

    /// <summary>
    /// Returns once every condition holds over <see cref="State"/>, re-checked on every change. On timeout the error
    /// names each condition with the value it actually had.
    /// </summary>
    public async Task<JsonObject> WaitAsync(IReadOnlyList<Condition> conditions, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (conditions.Count == 0)
        {
            throw new BenchException("wait needs at least one condition");
        }

        var done = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            var state = State();
            if (conditions.All(c => c.Holds(StatePath.Resolve(state, c.Path))))
            {
                done.TrySetResult(state);
            }
        }

        Changed += Check;
        try
        {
            Check();
            return await AwaitOrExplain(done.Task, timeout, cancellationToken, () =>
            {
                var state = State();
                return "timed out after " + timeout.TotalMilliseconds + " ms waiting for "
                    + string.Join(", ", conditions.Select(c => $"{c} (is {Condition.Text(StatePath.Resolve(state, c.Path))})"));
            });
        }
        finally
        {
            Changed -= Check;
        }
    }

    /// <summary>
    /// Returns the first frame after <paramref name="afterSeq"/> (default: from now) matching <paramref name="match"/>.
    /// Take <see cref="Cursor"/> before sending to wait for the answer to that send without racing it.
    /// </summary>
    public async Task<FrameRecord> ExpectAsync(FrameMatch match, TimeSpan timeout, long? afterSeq = null, CancellationToken cancellationToken = default)
    {
        var after = afterSeq ?? Cursor;
        var done = new TaskCompletionSource<FrameRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnFrame(FrameRecord frame)
        {
            if (frame.Seq > after && match.Matches(frame))
            {
                done.TrySetResult(frame);
            }
        }

        FrameObserved += OnFrame;
        try
        {
            if (Frames(after).FirstOrDefault(match.Matches) is { } already)
            {
                return already;
            }

            return await AwaitOrExplain(done.Task, timeout, cancellationToken, () =>
            {
                var seen = Frames(after, 8);
                var transport = _transport is null ? $"; no Pod is open ({_closedReason})" : "";
                return $"timed out after {timeout.TotalMilliseconds} ms waiting for frame '{match}'"
                    + (seen.Count == 0 ? "; no frame arrived" : "; frames seen: " + string.Join(", ", seen.Select(f => $"{f.Direction.ToString().ToLowerInvariant()} {f.Decoded.Text}")))
                    + transport;
            });
        }
        finally
        {
            FrameObserved -= OnFrame;
        }
    }

    private async Task<T> AwaitOrExplain<T>(Task<T> task, TimeSpan timeout, CancellationToken cancellationToken, Func<string> explain)
    {
        using var expired = new CancellationTokenSource(timeout, Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(expired.Token, cancellationToken);
        try
        {
            return await task.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (expired.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new BenchTimeoutException(explain());
        }
    }

    private void RaiseChanged() => Changed?.Invoke();

    public async ValueTask DisposeAsync()
    {
        await DetachAsync("the bench stopped");
        if (_ownsTrace)
        {
            Trace.Dispose();
        }
    }

    private sealed class Reader(byte pipe)
    {
        public byte Pipe { get; } = pipe;

        public CancellationTokenSource Stop { get; } = new();

        public Task? Loop { get; set; }
    }
}

/// <summary>A wait or an expectation that ran out of time; the message says what was there instead.</summary>
public sealed class BenchTimeoutException(string message) : BenchException(message);
