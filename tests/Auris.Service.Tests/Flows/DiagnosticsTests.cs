using Auris.Contracts.Pipe;
using Auris.Service.Commands;
using Auris.Service.Hosting;
using Auris.Service.Persistence;
using Auris.Service.Pipe;
using Auris.Service.Pods;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Auris.Service.Tests.Flows;

/// <summary>
/// docs/service/21-pipe-surface-audit.md §21 — the normal-release half of the pipe surface audit: what a client can now see
/// (`health`, `describe-environment`, `status-detail`, the widened pair state, `pair-changed`) and the one recovery it
/// can now perform (`re-enumerate`). `list-rejected` needs the USB seams and lives in <c>UsbPodDiscoveryTests</c>.
/// </summary>
public class DiagnosticsTests
{
    // ---------------------------------------------------------------- health

    [Fact]
    public async Task Health_ReportsEachSourceStarted_AndAFreshInstallAsSuch()
    {
        await using var host = await AurisTestHost.StartAsync();

        var health = (HealthInfo)(await host.RunOkAsync("health")).Data!;

        Assert.Contains(health.Sources, s => s is { Kind: DiscoverySourceKind.Pod, Name: "simulation", State: DiscoverySourceState.Running, Error: null });
        Assert.Contains(health.Sources, s => s is { Kind: DiscoverySourceKind.Audio, Name: "simulation", State: DiscoverySourceState.Running, Error: null });
        Assert.False(health.Persistence.StateFileExists);
        Assert.False(health.Persistence.Quarantined);
        Assert.Null(health.Persistence.FileSchemaVersion);
        Assert.Equal(PersistedState.CurrentSchemaVersion.ToString(), health.Persistence.SchemaVersion);
    }

    [Fact]
    public async Task Health_ReportsTheSchemaOnDisk_OnceThereIsAFile()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "auris-tests", Guid.NewGuid().ToString("N"));
        await using (var first = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"), dataDirectory))
        {
            await first.RunOkAsync("set-name --serial POD-1 --name Kept");
            Assert.True(((HealthInfo)(await first.RunOkAsync("health")).Data!).Persistence.StateFileExists);
        }

        await using var second = await AurisTestHost.StartAsync(dataDirectory: dataDirectory);
        var persistence = ((HealthInfo)(await second.RunOkAsync("health")).Data!).Persistence;

        Assert.Equal(PersistedState.CurrentSchemaVersion.ToString(), persistence.FileSchemaVersion);
        Assert.False(persistence.HasUnsavedChanges);
    }

    /// <summary>docs/service/03-macro-architecture.md §3.7, docs/service/21-pipe-surface-audit.md §21: the case the field exists for — a corrupt file and a fresh install used to look identical.</summary>
    [Fact]
    public async Task Health_SaysWhenStateJsonWasQuarantined()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "auris-tests", Guid.NewGuid().ToString("N"));
        var paths = new AurisPaths(dataDirectory);
        Directory.CreateDirectory(paths.Root);
        await File.WriteAllTextAsync(paths.StateFile, """{ "schemaVersion": "two" }""");

        await using var host = await AurisTestHost.StartAsync(dataDirectory: dataDirectory);
        var persistence = ((HealthInfo)(await host.RunOkAsync("health")).Data!).Persistence;

        Assert.True(persistence.Quarantined);
        Assert.NotNull(persistence.QuarantinePath);
        Assert.True(File.Exists(persistence.QuarantinePath));
        Assert.Empty((PodInfo[])(await host.RunOkAsync("list-pods")).Data!); // looks fresh — which is why the flag matters
    }

    [Fact]
    public async Task DiagnosticReads_AreAnsweredWhileStillInitializing()
    {
        var persistence = new GatedLoad();
        await using var host = await AurisTestHost.StartAsync(persistence: persistence, waitUntilReady: false);

        // A service stuck in bootstrap is exactly when someone asks what is missing.
        Assert.Equal(CommandStatus.Initializing, (await host.RunAsync("list-pods")).Status);
        await host.RunOkAsync("health");
        await host.RunOkAsync("describe-environment");
        await host.RunOkAsync("list-rejected");
        Assert.Equal(CommandStatus.Initializing, (await host.RunAsync("re-enumerate")).Status);

        persistence.Release();
        await host.Ready;
    }

    // ---------------------------------------------------------------- describe-environment

    [Fact]
    public async Task DescribeEnvironment_SaysWhichServiceThisIs()
    {
        await using var host = await AurisTestHost.StartAsync();

        var env = (EnvironmentInfo)(await host.RunOkAsync("describe-environment")).Data!;
        var paths = new AurisPaths(host.DataDirectory);

        Assert.Equal(host.PipeName, env.PipeName);
        Assert.Equal(paths.Root, env.DataDirectory);
        Assert.Equal(paths.StateFile, env.StateFile);
        Assert.Equal(paths.SettingsFile, env.SettingsFile);
        Assert.Equal(paths.LogsDirectory, env.LogsDirectory);
        Assert.True(env.SimulationEnabled);
        Assert.False(env.UsbEnabled);
        Assert.False(env.CoreAudioEnabled);
        Assert.Equal(BuildVariant.Name, env.BuildVariant);
#if AURIS_DEV_TOOLS
        Assert.True(env.DevToolsAvailable);
#else
        Assert.False(env.DevToolsAvailable);
#endif
#if AURIS_DEBUG_BRIDGE
        Assert.True(env.DebugBridgeCompiledIn);
#else
        Assert.False(env.DebugBridgeCompiledIn);
        Assert.False(env.DebugBridgeEnabled); // a release binary has no bridge, whatever the setting says (docs/service/18-release-variants.md §18.3)
#endif
    }

#if !AURIS_DEBUG_BRIDGE
    /// <summary>docs/service/18-release-variants.md §18.3: a release binary has no bridge, so the setting asking for one must not be reported as if it had.</summary>
    [Fact]
    public async Task DescribeEnvironment_NeverClaimsABridgeTheBinaryDoesNotHave()
    {
        await using var host = await AurisTestHost.StartAsync(settings: new Dictionary<string, string?> { ["Auris:DebugBridge:Enabled"] = "true" });

        var env = (EnvironmentInfo)(await host.RunOkAsync("describe-environment")).Data!;

        Assert.False(env.DebugBridgeEnabled);
    }
#endif

    // ---------------------------------------------------------------- re-enumerate

    [Fact]
    public async Task ReEnumerate_SaysWhenASourceCannotRepeatItsEnumeration()
    {
        await using var host = await AurisTestHost.StartAsync();

        var results = (ReenumerateResultInfo[])(await host.RunOkAsync("re-enumerate")).Data!;

        Assert.Contains(results, r => r is { Kind: DiscoverySourceKind.Pod, Outcome: ReenumerateOutcome.NotSupported });
        Assert.Contains(results, r => r is { Kind: DiscoverySourceKind.Audio, Outcome: ReenumerateOutcome.NotSupported });
    }

    [Fact]
    public async Task ReEnumerate_WithOneFlag_TouchesOnlyThatKind()
    {
        await using var host = await AurisTestHost.StartAsync();

        var pods = (ReenumerateResultInfo[])(await host.RunOkAsync("re-enumerate --pods")).Data!;
        var audio = (ReenumerateResultInfo[])(await host.RunOkAsync("re-enumerate --audio")).Data!;

        Assert.All(pods, r => Assert.Equal(DiscoverySourceKind.Pod, r.Kind));
        Assert.All(audio, r => Assert.Equal(DiscoverySourceKind.Audio, r.Kind));
        Assert.Equal(CommandStatus.InvalidArguments, (await host.RunAsync("re-enumerate --pods yes")).Status); // a flag takes no value
    }

    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21: the case `re-enumerate` exists for. A source that failed to start used to be logged once and never
    /// mentioned again, leaving the service "ready" with no discovery and no cure short of a restart.
    /// </summary>
    [Fact]
    public async Task ReEnumerate_RestartsASourceThatFailedToStart_AndItsPodsAppear()
    {
        var flaky = new FlakySource();
        await using var host = await AurisTestHost.StartAsync(services: s => s.AddSingleton<IPodDiscoverySource>(flaky));

        var before = (HealthInfo)(await host.RunOkAsync("health")).Data!;
        var failed = Assert.Single(before.Sources, s => s.Name == FlakySource.SourceName);
        Assert.Equal(DiscoverySourceState.FailedToStart, failed.State);
        Assert.Contains("not ready", failed.Error);

        var result = await host.RunOkAsync("re-enumerate --pods");
        var outcome = Assert.Single((ReenumerateResultInfo[])result.Data!, r => r.Name == FlakySource.SourceName);
        Assert.Equal(ReenumerateOutcome.Restarted, outcome.Outcome);
        Assert.Contains("1 restarted", result.Message);

        await host.Events.WaitForPodStatusAsync("FLAKY-1", PodStatus.Orphaned);
        var after = (HealthInfo)(await host.RunOkAsync("health")).Data!;
        Assert.Contains(after.Sources, s => s is { Name: FlakySource.SourceName, State: DiscoverySourceState.Running, Error: null });
    }

    [Fact]
    public async Task ReEnumerate_ReportsASourceThatStillFails_WithoutFailingTheCommand()
    {
        var flaky = new FlakySource(failures: int.MaxValue);
        await using var host = await AurisTestHost.StartAsync(services: s => s.AddSingleton<IPodDiscoverySource>(flaky));

        var result = await host.RunOkAsync("re-enumerate --pods");

        var outcome = Assert.Single((ReenumerateResultInfo[])result.Data!, r => r.Name == FlakySource.SourceName);
        Assert.Equal(ReenumerateOutcome.Failed, outcome.Outcome);
        Assert.Contains("not ready", outcome.Error);
        Assert.Contains(result.Data as ReenumerateResultInfo[] ?? [], r => r is { Name: "simulation", Outcome: ReenumerateOutcome.NotSupported });
    }

    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21: a source that stops working on its own is reported as <c>died</c>, pushed as <c>source-health-changed</c>,
    /// and brought back by <c>re-enumerate</c> — stopped first, then started again, rather than re-enumerated in place.
    /// </summary>
    [Fact]
    public async Task ASourceThatDies_IsReportedAndPushed_AndReEnumerateRestartsIt()
    {
        var dying = new DyingSource();
        await using var host = await AurisTestHost.StartAsync(services: s => s.AddSingleton<IPodDiscoverySource>(dying));
        var mark = host.Events.Mark();

        dying.Die("Accept loop gave up.");

        var died = await host.Events.WaitForDataAsync(PipeEventNames.SourceHealthChanged,
            d => d.GetProperty("name").GetString() == DyingSource.SourceName && d.GetProperty("state").GetString() == "died", mark);
        Assert.Equal("Accept loop gave up.", died.GetProperty("error").GetString());
        var health = (HealthInfo)(await host.RunOkAsync("health")).Data!;
        Assert.Contains(health.Sources, s => s is { Name: DyingSource.SourceName, State: DiscoverySourceState.Died });

        mark = host.Events.Mark();
        var result = await host.RunOkAsync("re-enumerate --pods");

        var outcome = Assert.Single((ReenumerateResultInfo[])result.Data!, r => r.Name == DyingSource.SourceName);
        Assert.Equal(ReenumerateOutcome.Restarted, outcome.Outcome);
        Assert.Equal(1, dying.Stops);
        Assert.Equal(2, dying.Starts);
        await host.Events.WaitForAsync(PipeEventNames.SourceHealthChanged,
            d => d.GetProperty("name").GetString() == DyingSource.SourceName && d.GetProperty("state").GetString() == "running", mark);
        var after = (HealthInfo)(await host.RunOkAsync("health")).Data!;
        Assert.Contains(after.Sources, s => s is { Name: DyingSource.SourceName, State: DiscoverySourceState.Running, Error: null });
    }

    // ---------------------------------------------------------------- status-detail

    [Fact]
    public async Task StatusDetail_ExplainsIncompatibleAndWarning_AndIsNullWhenThereIsNothingToExplain()
    {
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            h.Pods.PlugIn("POD-OK");
            h.Pods.PlugIn("POD-OLD", protocolVersion: 0);
            h.Pods.PlugIn("POD-MUTE", autoHandshake: false, handshakeTimeout: TimeSpan.FromMilliseconds(100));
        });

        await host.Events.WaitForPodStatusAsync("POD-OLD", PodStatus.Incompatible);
        await host.Events.WaitForPodStatusAsync("POD-MUTE", PodStatus.Warning);

        Assert.Null((await host.GetPodAsync("POD-OK")).StatusDetail);
        Assert.Contains("protocol v0", (await host.GetPodAsync("POD-OLD")).StatusDetail);
        Assert.Contains("no Handshake", (await host.GetPodAsync("POD-MUTE")).StatusDetail);
    }

    [Fact]
    public async Task StatusDetail_IsClearedWhenALateHandshakeRecoversThePod()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
            pod = h.Pods.PlugIn("POD-1", autoHandshake: false, handshakeTimeout: TimeSpan.FromMilliseconds(100)));
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Warning);
        var mark = host.Events.Mark();

        pod.SendHandshake();

        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Orphaned, mark);
        Assert.Null((await host.GetPodAsync("POD-1")).StatusDetail);
    }

    // ---------------------------------------------------------------- pair state

    [Fact]
    public async Task PairChanged_IsPushed_AndCarriesWhichSideIsMissing()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });
        await pod.NextStateSyncAsync();

        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await host.Events.WaitForAsync(PipeEventNames.PairChanged,
            d => d.GetProperty("channelState").GetString() == "operational" && d.GetProperty("podLive").GetBoolean() && d.GetProperty("audioPresent").GetBoolean());

        // Nothing is asked: the change arrives on its own, as root CLAUDE.md §4.1 requires.
        var mark = host.Events.Mark();
        host.Audio.RemoveEndpoint("mic");
        var suspended = await host.Events.WaitForDataAsync(PipeEventNames.PairChanged,
            d => d.GetProperty("channelState").GetString() == "suspended", mark);
        Assert.True(suspended.GetProperty("podLive").GetBoolean());
        Assert.False(suspended.GetProperty("audioPresent").GetBoolean());

        var status = (PairStateInfo)(await host.RunOkAsync("pair-status --serial POD-1")).Data!;
        Assert.True(status.PodLive);
        Assert.False(status.AudioPresent);
        Assert.False(status.SwallowingStaleInput);
    }

    [Fact]
    public async Task PairChanged_ReportsABracketOpeningAndClosing()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });
        await pod.NextStateSyncAsync();
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await pod.NextStateSyncAsync();
        var mark = host.Events.Mark();

        pod.BeginChange();
        await host.Events.WaitForAsync(PipeEventNames.PairChanged, d => d.GetProperty("isChangeInProgress").GetBoolean(), mark);
        pod.TouchVolume(0.3f);
        pod.EndChange();
        await host.Events.WaitForAsync(PipeEventNames.PairChanged, d => !d.GetProperty("isChangeInProgress").GetBoolean(), mark);
    }

    /// <summary>docs/service/03-macro-architecture.md §3.15: a re-paired Pod looks connected and does nothing while it swallows residue. That is now visible.</summary>
    [Fact]
    public async Task SwallowingStaleInput_IsVisible_AndClearsAtTheNextBracketBoundary()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
            h.Audio.AddEndpoint("spk", "Speakers", volume: 0.5f);
        });
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");
        await host.RunOkAsync("pair --serial POD-1 --endpoint spk");

        var status = (PairStateInfo)(await host.RunOkAsync("pair-status --serial POD-1")).Data!;
        Assert.True(status.SwallowingStaleInput);

        var mark = host.Events.Mark();
        pod.EndChange(); // the Pod's own force-close of the old bracket: residue, and the end of the swallow
        await host.Events.WaitForAsync(PipeEventNames.PairChanged, d => !d.GetProperty("swallowingStaleInput").GetBoolean(), mark);
    }

    // ---------------------------------------------------------------- command shape

    [Fact]
    public async Task SetName_WithNoTarget_NamesTheRealProblem()
    {
        await using var host = await AurisTestHost.StartAsync();

        var result = await host.RunAsync("set-name --name X");

        Assert.Equal(CommandStatus.InvalidArguments, result.Status);
        Assert.Contains("exactly one target", result.Message);
    }

    [Fact]
    public async Task Help_DeclaresAFlagAsAFlag()
    {
        await using var host = await AurisTestHost.StartAsync();

        var info = (CommandInfo)(await host.RunOkAsync("help --verb re-enumerate")).Data!;

        Assert.All(info.Options, o =>
        {
            Assert.Equal("flag", o.Type);
            Assert.False(o.Required);
        });
    }

    private static readonly DateTimeOffset Since = new(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TextMode_RendersNestedRecordsAsIndentedBlocks()
    {
        var health = new HealthInfo(
            [new DiscoverySourceInfo("usb", DiscoverySourceKind.Pod, DiscoverySourceState.FailedToStart, "boom", Since), new DiscoverySourceInfo("core-audio", DiscoverySourceKind.Audio, DiscoverySourceState.Running, null, Since)],
            EventLogSinkRegistered: true,
            new PersistenceInfo("2.2", "2.2", true, false, null, false));

        var text = TextResponseFormatter.Format(CommandResult.Ok(health));

        Assert.DoesNotContain("PersistenceInfo {", text); // the compiler-generated ToString the formatter used to fall back on
        Assert.DoesNotContain("DiscoverySourceInfo", text);
        // Text mode's own scalar forms (docs/service/05-command-surface.md §5): yes/no for booleans, "-" for null — nested levels use them too.
        Assert.Contains("  sources:\n    - name: usb\n      kind: pod\n      state: failed-to-start\n      error: boom\n      since-utc: ", text);
        Assert.Contains("    - name: core-audio\n      kind: audio\n      state: running\n      error: -\n      since-utc: ", text);
        Assert.Contains("  persistence:\n    schema-version: 2.2\n", text);
        Assert.Contains("  event-log-sink-registered: yes\n", text);
        Assert.DoesNotContain("\n\n", text); // an empty line would end the response early for a line-reading client
    }

    [Fact]
    public void TextMode_KeepsAListOfScalarsInline_AndSaysNoneForAnEmptyOne()
    {
        var text = TextResponseFormatter.Format(CommandResult.Ok(new TraceSubscriptionInfo("*", TraceLevel.Semantic, ["POD-1", "POD-2"])));
        var empty = TextResponseFormatter.Format(CommandResult.Ok(new TraceSubscriptionInfo("*", TraceLevel.Off, [])));

        Assert.DoesNotContain("  - POD-1", text);
        Assert.Contains("traced-pairs: ", text);
        Assert.Contains("POD-1", text);
        Assert.Contains("traced-pairs: (none)", empty);
    }

    // ---------------------------------------------------------------- fakes

    /// <summary>A Pod discovery source that fails to start a set number of times, then reports one Pod.</summary>
    private sealed class FlakySource(int failures = 1) : IPodDiscoverySource
    {
        public const string SourceName = "flaky";

        private readonly SimulatedPodDevice _pod = new("FLAKY-1", TimeSpan.FromSeconds(3));
        private int _attempts;

        public string Name => SourceName;

        public Task StartAsync(IPodDiscoverySink sink, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _attempts) <= failures)
            {
                throw new InvalidOperationException("Device stack not ready.");
            }

            sink.OnPodArrived(_pod.Serial, _pod.HostTransport);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>A Pod discovery source that starts fine and can then be made to report its own death.</summary>
    private sealed class DyingSource : IPodDiscoverySource
    {
        public const string SourceName = "dying";

        private IPodDiscoverySink? _sink;

        public int Starts { get; private set; }

        public int Stops { get; private set; }

        public string Name => SourceName;

        public void Die(string error) => _sink!.OnSourceFailed(Name, error);

        public Task StartAsync(IPodDiscoverySink sink, CancellationToken cancellationToken)
        {
            _sink = sink;
            Starts++;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Stops++;
            return Task.CompletedTask;
        }
    }

    private sealed class GatedLoad : IPersistenceManager
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _gate.TrySetResult();

        public async Task<PersistedState> LoadAsync(CancellationToken cancellationToken)
        {
            await _gate.Task.WaitAsync(cancellationToken);
            return PersistedState.Empty;
        }

        public Task SaveAsync(PersistedState state, CancellationToken cancellationToken) => Task.CompletedTask;
    }

}
