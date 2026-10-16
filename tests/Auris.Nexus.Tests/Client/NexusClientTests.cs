using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Tests.Infrastructure;

namespace Auris.Nexus.Tests.Client;

public class NexusClientTests
{
    private static FakeService ReadyService()
    {
        var service = new FakeService()
            .On("status", Fixtures.Ready())
            .On("list-pods", new[] { Fixtures.Pod() })
            .On("list-audio", new[] { Fixtures.Audio("audio-1", "POD-1") })
            .On("pair-status", Fixtures.Pair());
        service.Start();
        return service;
    }

    [Fact]
    public async Task ConnectNegotiatesJsonModeBeforeAnythingElse()
    {
        await using var service = ReadyService();
        await using var client = Fixtures.Client(service);

        await client.ConnectAsync();

        Assert.Equal("mode --output json", service.Received[0]);
    }

    [Fact]
    public async Task ConnectHydratesListsThenPairStatusForEveryPairedPod()
    {
        await using var service = ReadyService();
        await using var client = Fixtures.Client(service);

        var snapshot = await client.ConnectAsync();

        Assert.Single(snapshot.Pods);
        Assert.Single(snapshot.Audio);
        // The pull side of `pair-changed`: without it the device preview would render blank until something moved.
        Assert.Equal(42, Assert.Single(snapshot.Pairs).Volume);
        Assert.Contains("pair-status --serial POD-1", service.Received);
    }

    [Fact]
    public async Task WaitsOutServicesOwnInitializingPhase()
    {
        var calls = 0;
        var service = new FakeService()
            .On("status", _ => Fixtures.Ready(++calls < 3 ? ServicePhase.Initializing : ServicePhase.Ready))
            .On("list-pods", Array.Empty<PodInfo>())
            .On("list-audio", Array.Empty<AudioInfo>());
        service.Start();
        await using var _service = service;

        await using var client = Fixtures.Client(service, new NexusClientOptions
        {
            InitializingRetryDelay = TimeSpan.FromMilliseconds(10),
        });

        var snapshot = await client.ConnectAsync();

        Assert.Equal(ServicePhase.Ready, snapshot.Status.Phase);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task GivesUpOnAServiceThatStaysInitializing()
    {
        var service = new FakeService()
            .On("status", Fixtures.Ready(ServicePhase.Initializing));
        service.Start();
        await using var _service = service;

        await using var client = Fixtures.Client(service, new NexusClientOptions
        {
            InitializingRetryDelay = TimeSpan.FromMilliseconds(5),
            InitializingBudget = TimeSpan.FromMilliseconds(50),
        });

        await Assert.ThrowsAsync<TimeoutException>(() => client.ConnectAsync());
    }

    [Fact]
    public async Task RaisesTypedEventsForPushedStateChanges()
    {
        await using var service = ReadyService();
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();

        var podChanged = new TaskCompletionSource<PodInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var removed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.PodChanged += pod => podChanged.TrySetResult(pod);
        client.PodRemoved += serial => removed.TrySetResult(serial);

        await service.PublishAsync(PipeEventNames.PodChanged, Fixtures.Pod(status: PodStatus.Warning));
        await service.PublishAsync(PipeEventNames.PodRemoved, new RemovedInfo("POD-1"));

        Assert.Equal(PodStatus.Warning, (await podChanged.Task.WaitAsync(TimeSpan.FromSeconds(5))).Status);
        Assert.Equal("POD-1", await removed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task RaisesPairChanged_TheLiveSourceBehindTheDevicePreview()
    {
        await using var service = ReadyService();
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();

        var pairChanged = new TaskCompletionSource<PairStateInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.PairChanged += pair => pairChanged.TrySetResult(pair);

        await service.PublishAsync(PipeEventNames.PairChanged, Fixtures.Pair(volume: 77, muted: true));

        var pair = await pairChanged.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(77, pair.Volume);
        Assert.True(pair.Muted);
    }

#if AURIS_DEV_TOOLS
    [Fact]
    public async Task SubscribesToTheTraceStreamAndRaisesItsEvents()
    {
        await using var service = ReadyService();
        service.On("trace", new TraceSubscriptionInfo("POD-1", TraceLevel.Frames, ["POD-1"]));
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();

        var subscription = await client.TraceAsync("POD-1", TraceLevel.Frames);
        Assert.Contains("trace --serial POD-1 --level frames", service.Received);
        Assert.Equal(TraceLevel.Frames, subscription.Level);

        var dropped = new TaskCompletionSource<TraceDroppedInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var summary = new TaskCompletionSource<TraceSummaryInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.TraceDropped += d => dropped.TrySetResult(d);
        client.TraceSummary += s => summary.TrySetResult(s);

        await service.PublishAsync(PipeEventNames.TraceDropped, new TraceDroppedInfo(3));
        await service.PublishAsync(PipeEventNames.TraceSummary, Fixtures.Summary());

        // Both matter to the terminal: a dropped count is what turns a partial bracket into "12 of 15 shown".
        Assert.Equal(3, (await dropped.Task.WaitAsync(TimeSpan.FromSeconds(5))).Count);
        Assert.Equal(BracketOutcome.Discarded, (await summary.Task.WaitAsync(TimeSpan.FromSeconds(5))).Outcome);
    }

    [Fact]
    public async Task TraceAllOmitsTheSerialRatherThanSendingAnEmptyOne()
    {
        await using var service = ReadyService();
        service.On("trace", new TraceSubscriptionInfo("all", TraceLevel.Semantic, []));
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();

        await client.TraceAsync(serial: null);

        Assert.Contains("trace --all --level semantic", service.Received);
    }
#endif

    [Fact]
    public async Task ReEnumerateAsksForOnlyTheSourcesRequested()
    {
        await using var service = ReadyService();
        service.On("re-enumerate", Array.Empty<ReenumerateResultInfo>());
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();

        await client.ReEnumerateAsync(pods: true);
        await client.ReEnumerateAsync();

        Assert.Contains("re-enumerate --pods", service.Received);
        Assert.Contains("re-enumerate", service.Received);
    }

    /// <summary>
    /// Also found against a live Service: the endpoint count visibly climbed to 6 during a reconnect and snapped
    /// back to 3. The snapshot is several round trips, so an event landing mid-hydration describes state newer than
    /// part of it — raised immediately, the snapshot then overwrites it and that change is lost.
    /// </summary>
    [Fact]
    public async Task AnEventArrivingDuringHydrationIsAppliedAfterTheSnapshot_NotBeforeIt()
    {
        await using var service = ReadyService();
        var order = new List<string>();

        // Push an event from inside a hydration round trip, so it provably races the snapshot.
        service.On("list-audio", _ =>
        {
            service.PublishAsync(PipeEventNames.PodChanged, Fixtures.Pod(status: PodStatus.Warning)).GetAwaiter().GetResult();
            return new[] { Fixtures.Audio("audio-1", "POD-1") };
        });

        await using var client = Fixtures.Client(service);
        var seen = new TaskCompletionSource<PodInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Hydrated += _ => order.Add("hydrated");
        client.PodChanged += pod =>
        {
            order.Add("pod-changed");
            seen.TrySetResult(pod);
        };

        await client.ConnectAsync();
        var pod = await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["hydrated", "pod-changed"], order);
        Assert.Equal(PodStatus.Warning, pod.Status);
    }

    [Fact]
    public async Task PodDetection_StartsWithASnapshot_RaisesItsEvent_AndReportsALockHeldElsewhereAsAConflict()
    {
        await using var service = ReadyService();
        var held = false;
        service.On("start-pod-detection", _ => held
            ? new FakeService.Refusal(CommandStatus.Conflict, "in use")
            : new PodDetectionInfo(PodDetectionState.Detecting, []));
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();
        var pushed = new TaskCompletionSource<PodDetectionInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.PodDetectionChanged += info => pushed.TrySetResult(info);

        Assert.Equal(PodDetectionState.Detecting, (await client.StartPodDetectionAsync()).State);
        await service.PublishAsync(PipeEventNames.PodDetectionChanged,
            new PodDetectionInfo(PodDetectionState.TimedOut, [new PodCandidate("BOARD-1", 16L * 1024 * 1024, false, null, false)]));
        var info = await pushed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PodDetectionState.TimedOut, info.State);
        Assert.Equal("BOARD-1", Assert.Single(info.Candidates).Serial);

        held = true;
        var error = await Assert.ThrowsAsync<NexusCommandException>(() => client.StartPodDetectionAsync());
        Assert.Equal(CommandStatus.Conflict, error.Status);
    }

    [Fact]
    public async Task SurfacesANonOkStatusAsAFailedCommand()
    {
        await using var service = ReadyService();
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();

        var error = await Assert.ThrowsAsync<NexusCommandException>(() => client.ForgetAsync("POD-9"));

        Assert.Equal(CommandStatus.UnknownCommand, error.Status);
    }

    [Fact]
    public async Task StealingAnEndpointUnpairsItsCurrentOwnerFirst()
    {
        await using var service = ReadyService();
        service.On("pair", (object?)null).On("unpair", (object?)null);
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();

        await client.PairAsync("POD-2", "audio-1", stealFromSerial: "POD-1");

        var pairing = service.Received.Where(c => c.StartsWith("pair ") || c.StartsWith("unpair ")).ToList();
        Assert.Equal(["unpair --serial POD-1", "pair --serial POD-2 --endpoint audio-1"], pairing);
    }

    [Fact]
    public async Task DoesNotUnpairWhenTheStealTargetIsThePodItself()
    {
        await using var service = ReadyService();
        service.On("pair", (object?)null).On("unpair", (object?)null);
        await using var client = Fixtures.Client(service);
        await client.ConnectAsync();

        await client.PairAsync("POD-1", "audio-1", stealFromSerial: "POD-1");

        Assert.DoesNotContain(service.Received, c => c.StartsWith("unpair"));
    }

    [Fact]
    public async Task ReconnectsAndRehydratesAfterTheConnectionDrops()
    {
        await using var service = ReadyService();
        await using var client = Fixtures.Client(service, new NexusClientOptions
        {
            ReconnectInitialDelay = TimeSpan.FromMilliseconds(20),
        });
        await client.ConnectAsync();

        var rehydrated = new TaskCompletionSource<NexusSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Hydrated += snapshot => rehydrated.TrySetResult(snapshot);

        service.DropConnection();

        // The full re-read is what makes Service's decision not to sequence-number state events safe (docs/nexus/04-communication.md §4).
        var snapshot = await rehydrated.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(snapshot.Pods);
        Assert.Equal(NexusConnectionState.Connected, client.State);
    }

    /// <summary>
    /// Found against a live Service, not here: a connect that times out surfaces as an `OperationCanceledException`
    /// (the connect timeout is a linked `CancelAfter`), which the reconnect loop took for its own shutdown and gave
    /// up on the first attempt. A Service that came back a few seconds later was then never noticed at all.
    /// </summary>
    [Fact]
    public async Task KeepsRetryingAfterAConnectTimeout_AndRecoversWhenServiceReturns()
    {
        var service = ReadyService();
        var pipeName = service.PipeName;
        await using var client = Fixtures.Client(service, new NexusClientOptions
        {
            // Short enough that a few timeouts pass quickly, long enough to be a real timeout and not an instant fail.
            ConnectTimeout = TimeSpan.FromMilliseconds(200),
            ReconnectInitialDelay = TimeSpan.FromMilliseconds(20),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(50),
            ReconnectMaxAttempts = 2,
        });
        await client.ConnectAsync();

        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rehydrated = new TaskCompletionSource<NexusSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ConnectionStateChanged += state =>
        {
            if (state == NexusConnectionState.Disconnected)
            {
                disconnected.TrySetResult();
            }
        };
        client.Hydrated += snapshot => rehydrated.TrySetResult(snapshot);

        // Service goes away entirely, long enough that the fast burst is spent and the UI is told.
        await service.DisposeAsync();
        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(15));

        // ...and comes back on the same pipe, with no help from the user.
        await using var restarted = new FakeService(pipeName)
            .On("status", Fixtures.Ready())
            .On("list-pods", new[] { Fixtures.Pod() })
            .On("list-audio", new[] { Fixtures.Audio("audio-1", "POD-1") })
            .On("pair-status", Fixtures.Pair());
        restarted.Start();

        var snapshot = await rehydrated.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Single(snapshot.Pods);
        Assert.Equal(NexusConnectionState.Connected, client.State);
    }

    [Fact]
    public async Task ReportsDisconnectedWhileServiceIsAway()
    {
        var service = ReadyService();
        await using var client = Fixtures.Client(service, new NexusClientOptions
        {
            ConnectTimeout = TimeSpan.FromMilliseconds(100),
            ReconnectInitialDelay = TimeSpan.FromMilliseconds(10),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(20),
            ReconnectMaxAttempts = 2,
        });
        await client.ConnectAsync();

        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ConnectionStateChanged += state =>
        {
            if (state == NexusConnectionState.Disconnected)
            {
                disconnected.TrySetResult();
            }
        };

        await service.DisposeAsync();

        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(NexusConnectionState.Disconnected, client.State);
    }

    private static readonly ConnectionRejectedInfo NotConsole =
        new(ConnectionRejectionReason.NotActiveConsoleSession, "Auris Service only accepts the user signed in at this PC's console.");

    [Fact]
    public async Task ARefusedConnect_SaysWhy_InsteadOfJustFailing()
    {
        await using var service = ReadyService();
        service.Rejection = NotConsole;
        await using var client = Fixtures.Client(service);

        var ex = await Assert.ThrowsAsync<NexusConnectionRejectedException>(() => client.ConnectAsync());

        Assert.Equal(NotConsole, ex.Rejection);
        Assert.Equal(NotConsole, client.Rejection);
        Assert.Equal(NexusConnectionState.Disconnected, client.State);
    }

    [Fact]
    public async Task ARefusedReconnect_ReportsDisconnectedWithTheReason_AndClearsItOnceAccepted()
    {
        await using var service = ReadyService();
        await using var client = Fixtures.Client(service, new NexusClientOptions
        {
            ReconnectInitialDelay = TimeSpan.FromMilliseconds(10),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(50),
            ReconnectMaxAttempts = 100,
        });
        await client.ConnectAsync();

        var refused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rehydrated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ConnectionStateChanged += state =>
        {
            if (state == NexusConnectionState.Disconnected && client.Rejection is not null)
            {
                refused.TrySetResult();
            }
        };
        client.Hydrated += _ => rehydrated.TrySetResult();

        service.Rejection = NotConsole;
        service.DropConnection();

        // Well before the hundred-attempt fast burst could have run out: a refusal is reported at once.
        await refused.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(NotConsole, client.Rejection);

        // The user signs in at the console: the loop never stopped, so the next attempt gets in.
        service.Rejection = null;
        await rehydrated.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(client.Rejection);
        Assert.Equal(NexusConnectionState.Connected, client.State);
    }
}
