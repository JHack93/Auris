using System.Text.Json.Nodes;
using Auris.Contracts.Protocol;
using Auris.PodTestBench.Devices;
using Auris.PodTestBench.Loader;
using Auris.PodTestBench.Observation;
using Auris.PodTestBench.Protocol;
using Auris.PodTestBench.Service;
using Auris.PodTestBench.Tracing;

namespace Auris.PodTestBench.Suite;

/// <summary>What a run can reach besides the bench: the Pod-side probe, the USB device layer, the loader, arguments.</summary>
public sealed record SuiteEnvironment(
    IPodProbe? Probe = null,
    IPodHand? Hand = null,
    DeviceWatcher? Watcher = null,
    PodFollower? Follower = null,
    LoaderClient? Loader = null,
    IReadOnlyDictionary<string, string>? Arguments = null);

/// <summary>
/// The step vocabulary a scenario is written in. Every step is recorded — kind, text, time, the frames it covers, its
/// outcome — and written to the bench trace, so a failed run reads as a list of what happened, ending at what did not.
/// </summary>
/// <remarks>
/// Expectations start at the <em>mark</em>: where the last sending step began (or an explicit <see cref="Mark"/>), never
/// after the last frame sent, which the Pod's answer can already have overtaken.
/// </remarks>
public sealed class ScenarioContext
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long "nothing happens" is watched for. Above the Pod's resync grace (400 ms, docs/pod/02-usb-transport.md
    /// §2.8) and well above a gesture's own pace, so a frame that was coming has come.
    /// </summary>
    public const int QuietMs = 800;

    /// <summary>The Pod's stall verdict, docs/service/16-pod-protocol.md §16.5: 1000 ms, plus a margin for the poll.</summary>
    public const int StallVerdictMs = 1600;

    private readonly List<StepRecord> _steps = [];
    private long _mark;

    public ScenarioContext(PodBench bench, ServiceHelper service, SuiteEnvironment environment)
    {
        Bench = bench;
        Service = service;
        Environment = environment;
        _mark = bench.Cursor;
    }

    public PodBench Bench { get; }

    public ServiceHelper Service { get; }

    public SuiteEnvironment Environment { get; }

    public IReadOnlyList<StepRecord> Steps => _steps;

    public bool IsRealPod => Bench.Transport?.Kind == "winusb";

    public string Serial => Bench.Transport?.Identity.Serial.ToUpperInvariant() ?? throw new ScenarioFailedException("no Pod is open");

    /// <summary>An argument of the run (<c>suite run … firmware=…</c>), or null.</summary>
    public string? Argument(string name) => Environment.Arguments?.GetValueOrDefault(name);

    public static Exception Skip(string why) => new ScenarioSkippedException(why);

    /// <summary>Expectations from here on start after the current last frame.</summary>
    public void Mark() => Interlocked.Exchange(ref _mark, Bench.Cursor);

    public IReadOnlyList<FrameRecord> FramesSinceMark() => Bench.Frames(Interlocked.Read(ref _mark));

    // ---------------------------------------------------------------- sending

    public Task<SendResult> SendAsync<T>(T message)
        where T : unmanaged, IControlMessage
    {
        var bytes = ControlFrame.Encode(in message);
        Mark();
        return StepAsync("send", MessageCatalog.Decode(bytes).Text, () => Bench.SendFrameAsync(bytes), r => r.Status);
    }

    /// <summary>Exact bytes on the Control OUT pipe, as one transfer: malformed or coalesced frames.</summary>
    public Task<SendResult> SendRawAsync(byte[] bytes, string what)
    {
        var transport = Bench.Transport ?? throw new ScenarioFailedException("no Pod is open");
        Mark();
        return StepAsync("raw", $"{what}: {Convert.ToHexString(bytes)}", () => Bench.SendRawAsync(transport.ControlOut, bytes), r => r.Status);
    }

    /// <summary>
    /// The handshake and introduction Service performs for a paired, available endpoint (docs/service/16-pod-protocol.md
    /// §16.2, §16.7), as explicit frames — not the helper's, whose values a person at the console may have changed.
    /// Returns the Pod's <c>Handshake</c>; the Pod is controllable afterwards.
    /// </summary>
    public async Task<FrameRecord> ConnectAsync(ushort volume = 2000, bool muted = false)
    {
        await SendAsync(new HandshakeRequest());
        var handshake = await ExpectAsync("in Handshake");
        if (handshake.Decoded.Fields["ProtocolVersion"]?.GetValue<int>() != ProtocolInfo.Version)
        {
            throw new ScenarioFailedException($"the Pod speaks protocol {handshake.Decoded.Fields["ProtocolVersion"]}; this bench speaks {ProtocolInfo.Version}");
        }

        await IntroduceAsync(volume, muted);
        await WaitAsync("session.controllable=true");
        return handshake;
    }

    /// <summary><c>PodName</c> → <c>AudioName</c> → <c>StateSync</c>, Service's order for a Pod going live.</summary>
    public async Task IntroduceAsync(ushort volume = 2000, bool muted = false, string podName = "", string alias = "Suite Microphone")
    {
        await SendAsync(new PodName { Name = PodNameText.FromString(podName) });
        await SendAsync(new AudioName { Flow = AudioNameFlow.Capture, Alias = AudioAlias.FromString(alias) });
        await SendAsync(Sync(volume, muted));
    }

    /// <summary>
    /// Injection needs developer tools in the firmware: a Release build drops <c>SetVolume</c>/<c>SetMute</c>
    /// (docs/service/16-pod-protocol.md §16.1), so a scenario that injects is skipped on one.
    /// </summary>
    public void RequireDevTools()
    {
        if (Bench.Session.PodBuildType is null or PodBuildType.Release)
        {
            throw Skip($"needs a firmware with developer tools to inject; the Pod reported {Bench.Session.PodBuildType?.ToString() ?? "no Handshake"}");
        }
    }

    /// <summary>
    /// A real gesture on the volume arc, which an injection cannot replace where a frame must land inside the bracket.
    /// With a <see cref="IPodHand"/> it is played; otherwise a person is asked, through the trace, and the step returns
    /// when the Pod's <c>ChangeEnd</c> shows the gesture is over.
    /// </summary>
    public Task DragAsync(int fromPercent, int toPercent, int durationMs = 800)
    {
        Mark();
        if (Environment.Hand is { } hand)
        {
            return StepAsync("drag", $"volume arc {fromPercent}% → {toPercent}% over {durationMs} ms", () => hand.DragVolumeAsync(fromPercent, toPercent, durationMs));
        }

        Bench.Trace.Write(TraceLayer.Bench, "touch", $"PLEASE TOUCH THE POD: drag the volume arc slowly, about one second, within {PersonTimeout.TotalSeconds:0} s");
        return StepAsync("drag", "a person drags the volume arc", () => Bench.ExpectAsync(FrameMatch.Parse("in ChangeEnd"), PersonTimeout, Interlocked.Read(ref _mark)));
    }

    /// <summary>How long a step that asks a person to touch the Pod waits.</summary>
    public static readonly TimeSpan PersonTimeout = TimeSpan.FromSeconds(60);

    public static StateSync Sync(ushort volume, bool muted = false, StateSyncFlags flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable) =>
        new() { Volume = volume, Muted = muted ? (byte)1 : (byte)0, Flags = flags };

    // ---------------------------------------------------------------- observing

    /// <summary>The first frame since the mark matching <paramref name="match"/> (a <see cref="FrameMatch"/>, e.g. <c>in VolumeChanged Volume=4200</c>).</summary>
    public Task<FrameRecord> ExpectAsync(string match, TimeSpan? timeout = null) =>
        StepAsync("expect", match,
            () => Bench.ExpectAsync(FrameMatch.Parse(match), timeout ?? DefaultTimeout, Interlocked.Read(ref _mark)),
            f => $"#{f.Seq} at {f.TimeMs} ms: {f.Decoded.Text}");

    /// <summary>No frame matching <paramref name="match"/> since the mark, for <paramref name="windowMs"/>; fails the moment one arrives.</summary>
    public Task ExpectNoneAsync(string match, int windowMs = QuietMs) =>
        StepAsync("expect-none", $"{match} for {windowMs} ms", async () =>
        {
            FrameRecord frame;
            try
            {
                frame = await Bench.ExpectAsync(FrameMatch.Parse(match), TimeSpan.FromMilliseconds(windowMs), Interlocked.Read(ref _mark));
            }
            catch (BenchTimeoutException)
            {
                return true;
            }

            throw new ScenarioFailedException($"expected no '{match}', got #{frame.Seq} {frame.Direction.ToString().ToLowerInvariant()} {frame.Decoded.Text} at {frame.TimeMs} ms");
        }, _ => null);

    /// <summary>Until every condition holds over the bench's <c>state</c> document (e.g. <c>session.resync.unanswered&gt;=1</c>).</summary>
    public Task<JsonObject> WaitAsync(params string[] conditions) => WaitAsync(DefaultTimeout, conditions);

    public Task<JsonObject> WaitAsync(TimeSpan timeout, params string[] conditions) =>
        StepAsync("wait", string.Join(", ", conditions),
            () => Bench.WaitAsync(conditions.Select(Condition.Parse).ToList(), timeout),
            _ => null);

    /// <summary>
    /// Until every condition holds over the Pod's own state (<see cref="IPodProbe"/>). Without a probe — a real Pod —
    /// the step is recorded as skipped: what only the Pod's screen could show is not asserted.
    /// </summary>
    public Task PodAsync(params string[] conditions)
    {
        var text = string.Join(", ", conditions);
        if (Environment.Probe is not { } probe)
        {
            Record("pod", text, Bench.Trace.NowMs, Bench.Cursor, "skipped", "no Pod-side view on this transport");
            return Task.CompletedTask;
        }

        var parsed = conditions.Select(Condition.Parse).ToList();
        return StepAsync("pod", text, async () =>
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Check()
            {
                var state = probe.Read();
                if (parsed.All(c => c.Holds(StatePath.Resolve(state, c.Path))))
                {
                    done.TrySetResult();
                }
            }

            probe.Changed += Check;
            try
            {
                Check();
                try
                {
                    await done.Task.WaitAsync(DefaultTimeout, Bench.Time);
                }
                catch (TimeoutException)
                {
                    var state = probe.Read();
                    throw new ScenarioFailedException($"timed out after {DefaultTimeout.TotalMilliseconds} ms waiting for the Pod's "
                        + string.Join(", ", parsed.Select(c => $"{c} (is {Condition.Text(StatePath.Resolve(state, c.Path))})")));
                }
            }
            finally
            {
                probe.Changed -= Check;
            }

            return true;
        }, _ => null);
    }

    public Task DelayAsync(int ms, string why) =>
        StepAsync("delay", $"{ms} ms: {why}", async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(ms), Bench.Time);
            return true;
        }, _ => null);

    /// <summary>A fact the scenario checks itself; <paramref name="actual"/> says what was there when it does not hold.</summary>
    public void Assert(bool holds, string text, string? actual = null)
    {
        Record("assert", text, Bench.Trace.NowMs, Bench.Cursor, holds ? "passed" : "failed", holds ? null : actual);
        if (!holds)
        {
            throw new ScenarioFailedException(actual is null ? $"assertion failed: {text}" : $"assertion failed: {text} (was {actual})");
        }
    }

    /// <summary>The names of the frames since the mark, in wire order: what an order assertion compares.</summary>
    public string Sequence(bool inboundOnly = false) =>
        string.Join(" ", FramesSinceMark().Where(f => !inboundOnly || f.Direction == FrameDirection.In)
            .Select(f => (f.Direction == FrameDirection.In ? "<" : ">") + f.Name));

    // ---------------------------------------------------------------- recording

    /// <summary>Any action as one recorded step: helper calls, reading on and off, loader commands.</summary>
    public Task<T> StepAsync<T>(string kind, string text, Func<Task<T>> action) => StepAsync(kind, text, action, _ => null);

    public Task StepAsync(string kind, string text, Func<Task> action) =>
        StepAsync(kind, text, async () =>
        {
            await action();
            return true;
        }, _ => null);

    private async Task<T> StepAsync<T>(string kind, string text, Func<Task<T>> action, Func<T, string?> detail)
    {
        var start = Bench.Trace.NowMs;
        var from = Bench.Cursor;
        Bench.Trace.Write(TraceLayer.Bench, "step", $"{kind} {text}");
        try
        {
            var result = await action();
            Record(kind, text, start, from, "passed", detail(result));
            return result;
        }
        catch (Exception ex) when (ex is BenchException or IOException)
        {
            Record(kind, text, start, from, ex is ScenarioSkippedException ? "skipped" : "failed", ex.Message);
            throw ex is ScenarioFailedException or ScenarioSkippedException ? ex : new ScenarioFailedException($"{kind} {text}: {ex.Message}");
        }
    }

    private void Record(string kind, string text, double start, long from, string outcome, string? detail)
    {
        StepRecord step;
        lock (_steps)
        {
            step = new StepRecord(_steps.Count + 1, kind, text, Math.Round(start, 1), Bench.Trace.NowMs, from, Bench.Cursor, outcome, detail);
            _steps.Add(step);
        }

        if (outcome != "passed")
        {
            Bench.Trace.Write(TraceLayer.Bench, "step", $"{kind} {text}: {outcome}{(detail is null ? "" : $" ({detail})")}");
        }
    }
}
