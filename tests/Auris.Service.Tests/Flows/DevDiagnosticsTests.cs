using System.Text.Json.Nodes;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Diagnostics;
using Auris.Service.Hosting;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.Time.Testing;

namespace Auris.Service.Tests.Flows;

/// <summary>
/// docs/service/21-pipe-surface-audit.md §21's dev-only bucket — `drop-pod`, `save-now`, `reload-state` — plus the bounds of
/// <see cref="ServiceDiagnostics"/>. Like <see cref="DevSurfaceTests"/>, each half asserts the opposite of the other:
/// what the commands do where they are compiled in, and that a normal release cannot name them.
/// </summary>
public class DevDiagnosticsTests
{
    private static readonly string[] DevVerbs = ["drop-pod", "save-now", "reload-state", "trace"];

    [Fact]
    public void RejectedDevices_AreBounded_AndTheOldestGoFirst()
    {
        var time = new FakeTimeProvider();
        var diagnostics = new ServiceDiagnostics(time);

        for (var i = 0; i < 70; i++)
        {
            diagnostics.DeviceRejected($@"\\?\usb#dev{i:D2}", RejectionCategory.NotAPod, "not a Pod");
            time.Advance(TimeSpan.FromSeconds(1));
        }

        var rejected = diagnostics.RejectedDevices();
        Assert.Equal(64, rejected.Count);
        Assert.DoesNotContain(rejected, r => r.Path == @"\\?\usb#dev00");
        Assert.DoesNotContain(rejected, r => r.Path == @"\\?\usb#dev05");
        Assert.Contains(rejected, r => r.Path == @"\\?\usb#dev06");
        Assert.Contains(rejected, r => r.Path == @"\\?\usb#dev69");
    }

    [Fact]
    public void ARepeatedRefusal_RefreshesItsEntry_SoItIsNotTheOneEvicted()
    {
        var time = new FakeTimeProvider();
        var diagnostics = new ServiceDiagnostics(time);
        diagnostics.DeviceRejected("old", RejectionCategory.OpenFailed, "busy");
        time.Advance(TimeSpan.FromSeconds(1));

        for (var i = 0; i < 63; i++)
        {
            diagnostics.DeviceRejected($"filler{i}", RejectionCategory.NotAPod, "not a Pod");
        }

        time.Advance(TimeSpan.FromSeconds(1));
        diagnostics.DeviceRejected("old", RejectionCategory.OpenFailed, "still busy"); // seen again: now the newest
        diagnostics.DeviceRejected("new", RejectionCategory.NotAPod, "not a Pod");

        var rejected = diagnostics.RejectedDevices();
        Assert.Equal(64, rejected.Count);
        var old = Assert.Single(rejected, r => r.Path == "old");
        Assert.Equal(2, old.Count);
        Assert.Equal("still busy", old.Reason);
        Assert.True(old.LastSeenUtc > old.FirstSeenUtc);
    }

#if AURIS_DEV_TOOLS

    [Fact]
    public async Task DropPod_DetachesTheSession_LeavingSavedAttributesAlone()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await host.RunOkAsync("set-name --serial POD-1 --name Desk");

        await host.RunOkAsync("drop-pod --serial POD-1");

        await pod.Closed.WaitAsync(TimeSpan.FromSeconds(5)); // the transport really is closed
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);
        var info = await host.GetPodAsync("POD-1");
        Assert.Equal("Desk", info.Name); // not `forget`: nothing saved is touched
        Assert.NotNull(info.PairedAudioId);
        var status = (PairStateInfo)(await host.RunOkAsync("pair-status --serial POD-1")).Data!;
        Assert.False(status.PodLive);
        Assert.True(status.AudioPresent);
    }

    [Fact]
    public async Task DropPod_RefusesAPodWithNoLiveSession_AndAnUnknownOne()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"));
        await host.RunOkAsync("set-name --serial POD-1 --name Kept");
        host.Pods.Unplug("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);

        Assert.Equal(CommandStatus.Conflict, (await host.RunAsync("drop-pod --serial POD-1")).Status);
        Assert.Equal(CommandStatus.NotFound, (await host.RunAsync("drop-pod --serial NOPE")).Status);
    }

    [Fact]
    public async Task SaveNow_WritesEvenWhenNothingChanged()
    {
        await using var host = await AurisTestHost.StartAsync();
        var stateFile = new AurisPaths(host.DataDirectory).StateFile;
        Assert.False(File.Exists(stateFile)); // nothing has ever been dirty

        var result = await host.RunOkAsync("save-now");

        Assert.True(File.Exists(stateFile));
        Assert.Contains(stateFile, result.Message);
    }

    /// <summary>docs/service/21-pipe-surface-audit.md §21: memory mirrors the file afterwards, and every pair is rebuilt — including a working one.</summary>
    [Fact]
    public async Task ReloadState_ReadsTheFileBack_AndRebuildsEveryPair()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });
        await pod.NextStateSyncAsync();
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await host.RunOkAsync("set-name --serial POD-1 --name Before");
        Assert.Equal(Sync.Operational, (await pod.NextStateSyncAsync()).Flags);

        // An out-of-band edit, the thing `reload-state` exists to pick up.
        var stateFile = new AurisPaths(host.DataDirectory).StateFile;
        var json = JsonNode.Parse(await File.ReadAllTextAsync(stateFile))!;
        var podNode = json["pods"]!.AsArray().Single(p => p!["serial"]!.GetValue<string>() == "POD-1")!;
        podNode["name"] = "After";
        await File.WriteAllTextAsync(stateFile, json.ToJsonString());
        var mark = host.Events.Mark();

        var result = await host.RunOkAsync("reload-state");

        Assert.Contains("1 pairs", result.Message);
        Assert.Equal("After", (await host.GetPodAsync("POD-1")).Name);
        Assert.False(((HealthInfo)(await host.RunOkAsync("health")).Data!).Persistence.HasUnsavedChanges);

        // Rebuilt, not merely kept: the new pair introduces itself to the Pod again and is operational.
        await host.Events.WaitForAsync(PipeEventNames.PairChanged, d => d.GetProperty("channelState").GetString() == "operational", mark);
        Assert.Equal(Sync.Operational, (await pod.NextStateSyncAsync()).Flags);
        pod.BeginChange();
        pod.TouchVolume(0.8f);
        pod.EndChange();
        await host.Audio.Get("mic").WaitForStateAsync(s => Math.Abs(s.Volume - 0.8f) < 0.001f);
    }

    [Fact]
    public async Task ReloadState_DropsAPairingTheFileNoLongerHas()
    {
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });
        await host.RunOkAsync("set-name --serial POD-1 --name Kept");
        var stateFile = new AurisPaths(host.DataDirectory).StateFile;
        var unpaired = await File.ReadAllTextAsync(stateFile); // saved before any pairing existed

        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await File.WriteAllTextAsync(stateFile, unpaired);

        await host.RunOkAsync("reload-state");

        Assert.Null((await host.GetPodAsync("POD-1")).PairedAudioId);
        Assert.Equal(CommandStatus.Conflict, (await host.RunAsync("pair-status --serial POD-1")).Status);
    }

    [Fact]
    public async Task DevVerbs_AreDeclared()
    {
        await using var host = await AurisTestHost.StartAsync();
        var catalog = (IReadOnlyList<CommandInfo>)(await host.RunOkAsync("help")).Data!;

        foreach (var verb in DevVerbs)
        {
            Assert.Single(catalog, c => c.Verb == verb);
        }
    }

#else

    [Fact]
    public async Task NormalRelease_CannotNameTheDevDiagnostics()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"));
        var catalog = (IReadOnlyList<CommandInfo>)(await host.RunOkAsync("help")).Data!;

        foreach (var verb in DevVerbs)
        {
            Assert.DoesNotContain(catalog, c => c.Verb == verb);
            Assert.Equal(CommandStatus.UnknownCommand, (await host.RunAsync(verb)).Status);
        }

        // ...while the normal-release half of docs/service/21-pipe-surface-audit.md §21 is present.
        foreach (var verb in new[] { "health", "describe-environment", "list-rejected", "re-enumerate" })
        {
            Assert.Single(catalog, c => c.Verb == verb);
        }
    }

    [Fact]
    public void NormalRelease_HasNoTraceTap()
    {
        // docs/service/20-trace-stream.md §20.5: [Conditional] removes the call sites; the level can be set but nothing is ever emitted.
        var broadcaster = new CountingBroadcaster();
        var tracer = new PairTracer("POD-1", broadcaster, TimeProvider.System) { Level = TraceLevel.Frames };

        tracer.Atomic(TraceOrigin.Pair, "operational");
        tracer.BracketOpen(0.5, false);
        tracer.BracketSample("volume-changed", 0.6, null);
        tracer.BracketClose(BracketOutcome.Completed, 0.6, false);

        Assert.Equal(0, broadcaster.Count);
    }

    private sealed class CountingBroadcaster : ITraceBroadcaster
    {
        public int Count { get; private set; }

        public void BroadcastTrace(string serial, TraceLevel level, string eventName, object data) => Count++;
    }

#endif
}
