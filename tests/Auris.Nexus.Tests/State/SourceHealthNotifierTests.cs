using Auris.Contracts.Pipe;
using Auris.Nexus.State;
using Auris.Nexus.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Nexus.Tests.State;

/// <summary>docs/nexus/05-screens.md §5.9: a discovery source that is not running is a condition until Service says otherwise.</summary>
public class SourceHealthNotifierTests
{
    private static readonly DateTimeOffset Since = new(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);

    private static DiscoverySourceInfo Source(DiscoverySourceState state, string name = "winusb", DiscoverySourceKind kind = DiscoverySourceKind.Pod) =>
        new(name, kind, state, state == DiscoverySourceState.Running ? null : "boom", Since);

    private static async Task<(FakeService Service, Auris.Nexus.Client.NexusClient Client, NexusState State, NotificationCenter Center, SourceHealthNotifier Notifier)>
        ConnectedAsync(params DiscoverySourceInfo[] sources)
    {
        var service = new FakeService()
            .On("status", Fixtures.Ready())
            .On("list-pods", Array.Empty<PodInfo>())
            .On("list-audio", Array.Empty<AudioInfo>())
            .On("health", new HealthInfo(sources, EventLogSinkRegistered: false, new PersistenceInfo("2.2", null, false, false, null, false)))
            .On("re-enumerate", Array.Empty<ReenumerateResultInfo>());
        service.Start();

        var client = Fixtures.Client(service);
        var state = new NexusState(client, NullLogger<NexusState>.Instance);
        var center = new NotificationCenter();
        var notifier = new SourceHealthNotifier(state, client, center, NullLogger<SourceHealthNotifier>.Instance);
        await client.ConnectAsync();
        return (service, client, state, center, notifier);
    }

    private static async Task WhenAsync(NotificationCenter center, Func<bool> condition)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        center.Changed += () =>
        {
            if (condition())
            {
                done.TrySetResult();
            }
        };

        if (!condition())
        {
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task ASourceAlreadyDeadAtHydration_IsAnActiveCondition_NamedByWhatIsLost()
    {
        var (service, client, state, center, notifier) = await ConnectedAsync(
            Source(DiscoverySourceState.Running, "core-audio", DiscoverySourceKind.Audio),
            Source(DiscoverySourceState.FailedToStart));
        await using var _s = service;
        await using var _c = client;
        using var _st = state;
        using var _n = notifier;

        var active = Assert.Single(center.Active);
        Assert.Equal("Notify_PodDiscoveryDown", active.Title.Key);
#if AURIS_DEV_TOOLS
        Assert.Equal("winusb: boom", active.Detail);
#else
        Assert.Null(active.Detail); // which source and why are internals a normal release never shows
#endif
        Assert.Equal("Notify_RestartDiscovery", active.Action?.Label.Key);
    }

    [Fact]
    public async Task ADeathPushedLater_RaisesTheCondition_AndRunningAgainResolvesIt()
    {
        var (service, client, state, center, notifier) = await ConnectedAsync(Source(DiscoverySourceState.Running));
        await using var _s = service;
        await using var _c = client;
        using var _st = state;
        using var _n = notifier;
        Assert.Empty(center.Active);

        await service.PublishAsync(PipeEventNames.SourceHealthChanged, Source(DiscoverySourceState.Died));
        await WhenAsync(center, () => center.HasActive);

        await service.PublishAsync(PipeEventNames.SourceHealthChanged, Source(DiscoverySourceState.Running));
        await WhenAsync(center, () => !center.HasActive);

        var resolved = Assert.Single(center.History);
        Assert.Equal("Notify_PodDiscoveryRestored", resolved.ResolvedTitle?.Key);
    }

    [Fact]
    public async Task AudioSources_AreWordedAsSoundCards()
    {
        var (service, client, state, center, notifier) = await ConnectedAsync(Source(DiscoverySourceState.Died, "core-audio", DiscoverySourceKind.Audio));
        await using var _s = service;
        await using var _c = client;
        using var _st = state;
        using var _n = notifier;

        Assert.Equal("Notify_AudioDiscoveryDown", Assert.Single(center.Active).Title.Key);
    }

    [Fact]
    public async Task AReconnectThatStillSeesTheSameDeadSource_KeepsOneEntry()
    {
        var (service, client, state, center, notifier) = await ConnectedAsync(Source(DiscoverySourceState.Died));
        await using var _s = service;
        await using var _c = client;
        using var _st = state;
        using var _n = notifier;
        var before = Assert.Single(center.Active).Id;

        var rehydrated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Hydrated += _ => rehydrated.TrySetResult();
        service.DropConnection();
        await rehydrated.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(before, Assert.Single(center.Active).Id);
        Assert.Empty(center.History);
    }

    [Fact]
    public async Task TheAction_ReEnumeratesOnlyThatKind()
    {
        var (service, client, state, center, notifier) = await ConnectedAsync(Source(DiscoverySourceState.Died));
        await using var _s = service;
        await using var _c = client;
        using var _st = state;
        using var _n = notifier;

        await Assert.Single(center.Active).Action!.Run();

        Assert.Contains(service.Received, line => line.Contains("re-enumerate --pods") && !line.Contains("--audio"));
    }
}
