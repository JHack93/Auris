#if AURIS_DEV_TOOLS
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Diagnostics;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Auris.Service.Tests.Flows;

/// <summary>
/// docs/service/20-trace-stream.md §20 — the AurisPair trace stream. Dev builds only: a normal release has no `trace` verb,
/// which <see cref="DevDiagnosticsTests"/> asserts from the other side.
/// </summary>
public class TraceTests
{
    private static readonly TimeSpan ChangeTimeout = TimeSpan.FromSeconds(1); // AurisTestHost seeds change-timeout-ms=1000

    private static async Task<(AurisTestHost Host, SimulatedPodDevice Pod, SimulatedAudioEndpoint Mic)> StartPairedAsync(TimeProvider? time = null, PodBuildType buildType = PodBuildType.Release)
    {
        SimulatedPodDevice pod = null!;
        SimulatedAudioEndpoint mic = null!;
        var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1", buildType: buildType);
            mic = h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        }, timeProvider: time);

        await pod.NextStateSyncAsync();
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        Assert.Equal(Sync.Operational, (await pod.NextStateSyncAsync()).Flags);
        return (host, pod, mic);
    }

    private static Task TraceAsync(AurisTestHost host, string arguments, EventRecorder? client = null) =>
        host.RunOkAsync($"trace {arguments}", (client ?? host.Events).AsCaller());

    private static string Name(JsonElement data) => data.GetProperty("event").GetString()!;

    private static Task<JsonElement> SummaryAsync(EventRecorder client, string name, int after = 0) =>
        client.WaitForDataAsync(PipeEventNames.TraceSummary, d => Name(d) == name, after);

    /// <summary>
    /// Removing the endpoint suspends the pair by one of two paths, and which one wins is a genuine race: the departure
    /// arriving through discovery ("suspended"), or a Core Audio echo still in flight reaching the pair first and finding
    /// the endpoint gone ("endpoint-fault", docs/service/03-macro-architecture.md §3.6). Both mean the same thing to a viewer, and both are correct.
    /// </summary>
    private static Task<JsonElement> SuspensionAsync(EventRecorder client, int after = 0) =>
        client.WaitForDataAsync(PipeEventNames.TraceSummary, d => IsSuspension(d), after);

    private static bool IsSuspension(JsonElement data) => Name(data) is "suspended" or "endpoint-fault";

    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.01;

    /// <summary>The pipe omits null fields (PipeProtocol.JsonOptions), so "no bracket" arrives as an absent one.</summary>
    private static long? Bracket(JsonElement data) =>
        data.TryGetProperty("bracket", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt64() : null;

    // ---------------------------------------------------------------- docs/service/20-trace-stream.md §20.2 levels

    [Fact]
    public async Task Semantic_CollapsesAWholeBracketIntoOneSummary_AndHandsOverNoFrames()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1");
        var mark = host.Events.Mark();

        pod.BeginChange();
        pod.TouchVolume(0.2f);
        pod.TouchVolume(0.3f);
        pod.TouchVolume(0.4f);
        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.4f) < 0.001f);
        pod.EndChange();

        var summary = await SummaryAsync(host.Events, "change", mark);
        Assert.Equal("completed", summary.GetProperty("outcome").GetString());
        Assert.Equal(3, summary.GetProperty("frameCount").GetInt32());
        Assert.True(Near(0.5, summary.GetProperty("fromVolume").GetDouble()));
        Assert.True(Near(0.4, summary.GetProperty("toVolume").GetDouble()));
        Assert.False(summary.GetProperty("partial").GetBoolean());
        Assert.Equal("pod", summary.GetProperty("origin").GetString());
        Assert.NotNull(Bracket(summary));

        // The summary is emitted after every frame of its bracket, so by now any frame would already be here.
        Assert.Empty(host.Events.All(PipeEventNames.TraceFrame, mark));
    }

    [Fact]
    public async Task Frames_CarryTheirBracketsId_AndTheSummaryComesAfterThem()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1 --level frames");
        var mark = host.Events.Mark();

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        pod.TouchVolume(0.4f);
        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.4f) < 0.001f);
        pod.EndChange();
        var summary = await SummaryAsync(host.Events, "change", mark);
        var bracket = Bracket(summary);
        Assert.NotNull(bracket);

        var trace = host.Events.Trace(mark);
        var summaryAt = trace.ToList().FindIndex(t => t.Event == PipeEventNames.TraceSummary);
        var gesture = trace.Take(summaryAt).Where(t => Name(t.Data) is "change-start" or "volume-changed").ToArray();

        Assert.Equal(["change-start", "volume-changed", "volume-changed"], gesture.Select(t => Name(t.Data)));
        Assert.All(gesture, t => Assert.Equal(bracket, Bracket(t.Data)));

        // docs/service/20-trace-stream.md §20.2: level 2 is level 1 plus the frames, so the summary is there too — and it is the resync after it,
        // outside any bracket, that the Pod actually receives.
        var resync = await host.Events.WaitForDataAsync(PipeEventNames.TraceFrame, d => Name(d) == "state-sync-forced", mark);
        Assert.Null(Bracket(resync));
    }

    [Fact]
    public async Task Seq_IsStrictlyIncreasingWithinAPair()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1 --level frames");
        var mark = host.Events.Mark();

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        pod.EndChange();
        await SummaryAsync(host.Events, "change", mark);
        mic.SimulateExternalChange(volume: 0.9f);
        await host.Events.WaitForAsync(PipeEventNames.TraceFrame, d => Name(d) == "state-sync", mark);

        var seqs = host.Events.Trace(mark).Select(t => t.Data.GetProperty("seq").GetInt64()).ToArray();
        Assert.True(seqs.Length >= 5);
        Assert.Equal(seqs.Order(), seqs);
        Assert.Equal(seqs.Length, seqs.Distinct().Count());
    }

    [Fact]
    public async Task ABracketTheTimeoutClosed_SaysSo()
    {
        var time = new FakeTimeProvider();
        var (host, pod, mic) = await StartPairedAsync(time);
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1");
        var mark = host.Events.Mark();

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.3f) < 0.001f);
        time.Advance(ChangeTimeout * 1.5); // the Pod stopped talking mid-gesture

        var summary = await SummaryAsync(host.Events, "change", mark);
        Assert.Equal("timed-out", summary.GetProperty("outcome").GetString());
        Assert.Equal(1, summary.GetProperty("frameCount").GetInt32());
    }

    [Fact]
    public async Task TracingArmedMidBracket_StillReportsIt_FlaggedPartial()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.3f) < 0.001f);

        await TraceAsync(host, "--serial POD-1");
        var mark = host.Events.Mark();
        pod.TouchVolume(0.35f);
        pod.EndChange();

        // docs/service/20-trace-stream.md §20.2: level 1 is never silent when something happened — an incomplete record beats none.
        var summary = await SummaryAsync(host.Events, "change", mark);
        Assert.True(summary.GetProperty("partial").GetBoolean());
        Assert.Equal("completed", summary.GetProperty("outcome").GetString());
        Assert.True(Near(0.35, summary.GetProperty("toVolume").GetDouble()));
    }

    /// <summary>
    /// A bracket the pair abandoned because it lost a side must not leave its id behind: whatever the pair does next is
    /// outside any bracket, and a viewer grouping on that id would otherwise file it under a gesture that already died.
    /// </summary>
    [Fact]
    public async Task ABracketCutShortBySuspension_IsReportedAsDiscarded_AndLeavesNoIdBehind()
    {
        var (host, pod, mic) = await StartPairedAsync();
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1 --level frames");
        var mark = host.Events.Mark();

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.3f) < 0.001f);
        host.Audio.RemoveEndpoint("mic");

        var summary = await SummaryAsync(host.Events, "change", mark);
        Assert.Equal("discarded", summary.GetProperty("outcome").GetString());
        Assert.Contains("endpoint", summary.GetProperty("detail").GetString());
        await SuspensionAsync(host.Events, mark);

        // Everything after the discard is outside any bracket — the id died with the gesture.
        var afterDiscard = host.Events.Trace(mark)
            .SkipWhile(t => t.Event != PipeEventNames.TraceSummary || Name(t.Data) != "change")
            .Skip(1)
            .ToArray();
        Assert.NotEmpty(afterDiscard);
        Assert.All(afterDiscard, t => Assert.Null(Bracket(t.Data)));
    }

    [Fact]
    public async Task InputDroppedWhileSuspended_IsStillReported()
    {
        var (host, pod, _) = await StartPairedAsync();
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1");
        host.Audio.RemoveEndpoint("mic");
        await SuspensionAsync(host.Events);
        var mark = host.Events.Mark();

        pod.TouchVolume(0.3f);

        var dropped = await SummaryAsync(host.Events, "dropped", mark);
        Assert.Contains("not operational", dropped.GetProperty("detail").GetString());
    }

    // ---------------------------------------------------------------- docs/service/20-trace-stream.md §20.4 subscription and addressing

    [Fact]
    public async Task NothingIsTraced_ForASessionThatDidNotAsk()
    {
        var (host, pod, _) = await StartPairedAsync();
        await using var owned = host;
        var watcher = host.AddClient();
        await TraceAsync(host, "--serial POD-1", watcher);
        var mark = host.Events.Mark();

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        pod.EndChange();
        await SummaryAsync(watcher, "change");

        Assert.Empty(host.Events.Trace(mark));
    }

    [Fact]
    public async Task TwoSessions_EachGetTheirOwnLevel()
    {
        var (host, pod, _) = await StartPairedAsync();
        await using var owned = host;
        var semantic = host.AddClient();
        await TraceAsync(host, "--serial POD-1 --level frames");
        await TraceAsync(host, "--serial POD-1", semantic);

        pod.BeginChange();
        pod.TouchVolume(0.3f);
        pod.EndChange();
        await SummaryAsync(host.Events, "change");
        await SummaryAsync(semantic, "change");

        // Production follows the frames subscriber; delivery does not hand those frames to the semantic one.
        Assert.NotEmpty(host.Events.All(PipeEventNames.TraceFrame));
        Assert.Empty(semantic.All(PipeEventNames.TraceFrame));
    }

    [Fact]
    public async Task ASubscriptionArmedBeforePairing_WatchesThePairFromItsFirstEvent()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });
        await pod.NextStateSyncAsync();

        await TraceAsync(host, "--serial POD-1"); // accepted although nothing is paired yet
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");

        var first = await SummaryAsync(host.Events, "operational");
        Assert.Equal("POD-1", first.GetProperty("serial").GetString());
    }

    [Fact]
    public async Task All_CoversPairsCreatedLater_AndAnExplicitSerialWinsOverIt()
    {
        SimulatedPodDevice pod1 = null!, pod2 = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod1 = h.Pods.PlugIn("POD-1");
            pod2 = h.Pods.PlugIn("POD-2");
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
            h.Audio.AddEndpoint("spk", "Speakers", volume: 0.5f);
        });
        await pod1.NextStateSyncAsync();
        await pod2.NextStateSyncAsync();

        await TraceAsync(host, "--all");
        await TraceAsync(host, "--serial POD-2 --level frames");
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await host.RunOkAsync("pair --serial POD-2 --endpoint spk");
        await SummaryAsync(host.Events, "operational");
        var mark = host.Events.Mark();

        foreach (var pod in new[] { pod1, pod2 })
        {
            pod.BeginChange(); // docs/service/03-macro-architecture.md §3.6: every Pod change is bracketed, and level 1 reports brackets
            pod.TouchVolume(0.3f);
            pod.EndChange();
        }

        await host.Events.WaitForAsync(PipeEventNames.TraceSummary, d => d.GetProperty("serial").GetString() == "POD-1" && Name(d) == "change", mark);
        await host.Events.WaitForAsync(PipeEventNames.TraceSummary, d => d.GetProperty("serial").GetString() == "POD-2" && Name(d) == "change", mark);

        var frames = host.Events.All(PipeEventNames.TraceFrame, mark).Select(e => e.GetProperty("data").GetProperty("serial").GetString()).ToArray();
        Assert.Contains("POD-2", frames);
        Assert.DoesNotContain("POD-1", frames);
    }

    [Fact]
    public async Task Off_StopsDelivery_AndOffForAllClearsExplicitSerialsToo()
    {
        var (host, pod, _) = await StartPairedAsync();
        await using var owned = host;
        var subscriptions = host.Services.GetRequiredService<TraceSubscriptions>();

        await TraceAsync(host, "--serial POD-1 --level frames");
        await TraceAsync(host, "--all");
        Assert.Equal(TraceLevel.Frames, subscriptions.EffectiveLevel("POD-1"));

        // A per-serial subscription surviving "turn it all off" would keep producing for someone who believes it stopped.
        await TraceAsync(host, "--all --level off");
        Assert.Equal(TraceLevel.Off, subscriptions.EffectiveLevel("POD-1"));
        Assert.False(subscriptions.Any);

        var mark = host.Events.Mark();
        pod.TouchVolume(0.3f);
        pod.TouchVolume(0.35f);
        await host.Events.WaitForAsync(PipeEventNames.PairChanged, d => d.TryGetProperty("volume", out var v) && Near(0.35, v.GetDouble()), mark);
        Assert.Empty(host.Events.Trace(mark));
    }

    [Fact]
    public async Task Trace_RequiresExactlyOneTarget()
    {
        await using var host = await AurisTestHost.StartAsync();

        Assert.Equal(CommandStatus.InvalidArguments, (await host.RunAsync("trace")).Status);
        Assert.Equal(CommandStatus.InvalidArguments, (await host.RunAsync("trace --serial POD-1 --all")).Status);
        Assert.Equal(CommandStatus.InvalidArguments, (await host.RunAsync("trace --all --level loud")).Status);
    }

    /// <summary>
    /// docs/service/20-trace-stream.md §20.4: the case that would otherwise leak. A dev terminal killed rather than closed sends no `trace off`; the
    /// session going away must release its subscriptions so the pair stops producing for nobody.
    /// </summary>
    [Fact]
    public async Task AnAbruptDisconnect_ReleasesTheSessionsSubscriptions()
    {
        var (host, _, _) = await StartPairedAsync();
        await using var owned = host;
        var subscriptions = host.Services.GetRequiredService<TraceSubscriptions>();

        var client = await host.ConnectAsync();
        var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        var reader = new StreamReader(client, Encoding.UTF8);
        await writer.WriteLineAsync("mode --output json");
        await reader.ReadLineAsync();
        await writer.WriteLineAsync("trace --all --level frames");
        Assert.Contains("\"ok\"", await reader.ReadLineAsync());
        Assert.Equal(TraceLevel.Frames, subscriptions.EffectiveLevel("POD-1"));

        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        subscriptions.Changed += () =>
        {
            if (!subscriptions.Any)
            {
                released.TrySetResult();
            }
        };

        client.Dispose(); // no `trace off`, no `exit`
        await released.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TraceLevel.Off, subscriptions.EffectiveLevel("POD-1"));
    }

    /// <summary>
    /// A text-mode session's subscription could never deliver, so it is refused — including one that asks for a JSON reply
    /// with --output, which formats that reply and not the connection; the refusal says so. Turning a trace off stays allowed.
    /// </summary>
    [Fact]
    public async Task ATextModeSession_IsRefusedATrace_AndNeverHandedTraceLines()
    {
        var (host, pod, _) = await StartPairedAsync();
        await using var owned = host;
        var subscriptions = host.Services.GetRequiredService<TraceSubscriptions>();

        await using var client = await host.ConnectAsync();
        var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        var reader = new StreamReader(client, Encoding.UTF8);
        async Task<string> SendAsync(string line)
        {
            await writer.WriteLineAsync(line);
            var first = (await reader.ReadLineAsync())!;
            if (!first.StartsWith('{'))
            {
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync()))
                {
                }
            }

            return first;
        }

        Assert.StartsWith("ERROR invalid-arguments", await SendAsync("trace --serial POD-1"));
        var asJson = await SendAsync("trace --serial POD-1 --level frames --output json");
        Assert.Contains("\"invalid-arguments\"", asJson);
        Assert.Contains("mode --output json", asJson);
        Assert.False(subscriptions.Any);
        Assert.StartsWith("OK", await SendAsync("trace --serial POD-1 --level off"));

        // A JSON watcher proves the occurrence happened; the text session's next line must still be its own response.
        var watcher = host.AddClient();
        await TraceAsync(host, "--serial POD-1", watcher);
        pod.BeginChange();
        pod.TouchVolume(0.3f);
        pod.EndChange();
        await SummaryAsync(watcher, "change");

        await writer.WriteLineAsync("status");
        Assert.StartsWith("OK", await reader.ReadLineAsync());
    }

    // ---------------------------------------------------------------- docs/service/20-trace-stream.md §20.1 commands as causes

    [Fact]
    public async Task PairCommands_AreTracedAsCommands_IncludingARefusedOne()
    {
        var (host, _, _) = await StartPairedAsync();
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1");
        var mark = host.Events.Mark();

        await host.RunOkAsync("set-volume --serial POD-1 --level 30");
        var set = await SummaryAsync(host.Events, "set-volume", mark);
        Assert.Equal("command", set.GetProperty("origin").GetString());
        Assert.True(Near(0.3, set.GetProperty("toVolume").GetDouble()));

        host.Audio.RemoveEndpoint("mic");
        await SuspensionAsync(host.Events, mark);
        Assert.Equal(CommandStatus.Conflict, (await host.RunAsync("set-mute --serial POD-1 --state on")).Status);

        var refused = await SummaryAsync(host.Events, "set-mute", mark);
        Assert.Contains("refused", refused.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task EventsCarryNoSession_EvenWhenAnotherSessionCausedThem()
    {
        var (host, _, _) = await StartPairedAsync();
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1");
        var mark = host.Events.Mark();

        await host.RunOkAsync("set-volume --serial POD-1 --level 30", new TestCaller()); // a different session

        var set = await SummaryAsync(host.Events, "set-volume", mark);
        var names = set.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.DoesNotContain(names, n => n.Contains("session", StringComparison.OrdinalIgnoreCase) || n.Contains("caller", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SetNameOnThePairedEndpoint_IsTracedAheadOfTheResync()
    {
        var (host, _, _) = await StartPairedAsync();
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1 --level frames");
        var mark = host.Events.Mark();

        await host.RunOkAsync("set-name --endpoint mic --name Studio");

        var note = await SummaryAsync(host.Events, "set-name", mark);
        Assert.Contains("Studio", note.GetProperty("detail").GetString());
        var resync = await host.Events.WaitForDataAsync(PipeEventNames.TraceFrame, d => Name(d) == "state-sync-forced", mark);
        Assert.True(note.GetProperty("seq").GetInt64() < resync.GetProperty("seq").GetInt64());
    }

    [Fact]
    public async Task Unpair_IsThePairsLastWord()
    {
        var (host, _, _) = await StartPairedAsync();
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1");
        var mark = host.Events.Mark();

        await host.RunOkAsync("unpair --serial POD-1");

        // The note is queued ahead of the teardown and drained by it: it is delivered, and nothing follows it.
        var note = await SummaryAsync(host.Events, "unpair", mark);
        Assert.Contains("destroyed", note.GetProperty("detail").GetString());
        Assert.Equal("unpair", Name(host.Events.Trace(mark)[^1].Data));
    }

    [Fact]
    public async Task Forget_IsTracedBeforeThePairGoes()
    {
        var (host, _, _) = await StartPairedAsync();
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1");
        var mark = host.Events.Mark();

        await host.RunOkAsync("forget --serial POD-1");

        await SummaryAsync(host.Events, "forget", mark);
    }

    [Fact]
    public async Task Injection_IsTracedAheadOfTheGestureThePodReplays()
    {
        var (host, pod, mic) = await StartPairedAsync(buildType: PodBuildType.DevRelease);
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1");
        var mark = host.Events.Mark();

        await host.RunOkAsync("inject-volume --serial POD-1 --level 75");
        await pod.NextAsync<SetVolume>();

        // The Pod answers an injection as if a finger had done it: a bracket of its own, origin "pod" like any other.
        pod.BeginChange();
        pod.TouchVolume(0.75f);
        await mic.WaitForStateAsync(s => Math.Abs(s.Volume - 0.75f) < 0.001f);
        pod.EndChange();
        var change = await SummaryAsync(host.Events, "change", mark);
        Assert.Equal("pod", change.GetProperty("origin").GetString());

        // What tells it apart is the note in front of it (docs/service/22-first-real-pod-run.md §22.2's finding 2).
        var note = await SummaryAsync(host.Events, "inject-volume", mark);
        Assert.Contains("75", note.GetProperty("detail").GetString());
        Assert.True(note.GetProperty("seq").GetInt64() < change.GetProperty("seq").GetInt64());

        await host.RunOkAsync("inject-mute --serial POD-1 --state on");
        var mute = await SummaryAsync(host.Events, "inject-mute", mark);
        Assert.Equal("mute on", mute.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task RePairing_IsTracedOnTheOldPairAndOnTheNewOne()
    {
        var (host, _, _) = await StartPairedAsync();
        await using var owned = host;
        host.Audio.AddEndpoint("spk", "Speakers", volume: 0.7f);
        await host.Events.WaitForAsync(PipeEventNames.AudioChanged, d => d.GetProperty("friendlyName").GetString()!.Contains("Speakers"));
        await TraceAsync(host, "--serial POD-1");
        var mark = host.Events.Mark();

        await host.RunOkAsync("pair --serial POD-1 --endpoint spk");
        await SummaryAsync(host.Events, "operational", mark);

        var notes = host.Events.All(PipeEventNames.TraceSummary, mark).Select(e => e.GetProperty("data")).Where(d => Name(d) == "pair").ToArray();
        Assert.Equal(2, notes.Length);
        Assert.Contains("replaced", notes[0].GetProperty("detail").GetString());

        // Two pair instances, two seq counters: the new pair starts again, which is what the (serial, bracket) key allows.
        Assert.True(notes[1].GetProperty("seq").GetInt64() <= notes[0].GetProperty("seq").GetInt64());
    }

    [Fact]
    public async Task DropPod_IsTracedAsTheCauseOfTheSuspension()
    {
        var (host, _, _) = await StartPairedAsync();
        await using var owned = host;
        await TraceAsync(host, "--serial POD-1");
        var mark = host.Events.Mark();

        await host.RunOkAsync("drop-pod --serial POD-1");

        var note = await SummaryAsync(host.Events, "drop-pod", mark);
        var suspended = await SummaryAsync(host.Events, "suspended", mark);
        Assert.True(note.GetProperty("seq").GetInt64() < suspended.GetProperty("seq").GetInt64());
    }

    [Fact]
    public async Task ReloadState_IsTracedOnTheOldPairAndOnTheRebuiltOne()
    {
        var (host, _, _) = await StartPairedAsync();
        await using var owned = host;
        await host.RunOkAsync("save-now");
        await TraceAsync(host, "--serial POD-1");
        var mark = host.Events.Mark();

        await host.RunOkAsync("reload-state");
        await SummaryAsync(host.Events, "operational", mark);

        var details = host.Events.All(PipeEventNames.TraceSummary, mark)
            .Select(e => e.GetProperty("data"))
            .Where(d => Name(d) == "reload-state")
            .Select(d => d.GetProperty("detail").GetString())
            .ToArray();
        Assert.Equal(2, details.Length);
        Assert.Contains("destroyed", details[0]);
        Assert.Contains("rebuilt", details[1]);
    }
}
#endif
