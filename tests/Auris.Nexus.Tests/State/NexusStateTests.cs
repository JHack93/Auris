using Auris.Contracts.Pipe;
using Auris.Nexus.State;
using Auris.Nexus.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Nexus.Tests.State;

public class NexusStateTests
{
    private static async Task<(FakeService Service, Auris.Nexus.Client.NexusClient Client, NexusState State)> ConnectedAsync()
    {
        var service = new FakeService()
            .On("status", Fixtures.Ready())
            .On("list-pods", new[] { Fixtures.Pod() })
            .On("list-audio", new[] { Fixtures.Audio("audio-1", "POD-1") })
            .On("pair-status", Fixtures.Pair());
        service.Start();

        var client = Fixtures.Client(service);
        var state = new NexusState(client, NullLogger<NexusState>.Instance);
        await client.ConnectAsync();
        return (service, client, state);
    }

    [Fact]
    public async Task FillsItselfFromTheHydrationSnapshot()
    {
        var (service, client, state) = await ConnectedAsync();
        await using var _s = service;
        await using var _c = client;
        using var _st = state;

        Assert.Single(state.Pods);
        Assert.Equal("POD-1", state.OwnerOf("audio-1"));
        Assert.Equal(42, state.FindPair("POD-1")?.Volume);
    }

    [Fact]
    public async Task ForgettingAPodDropsItsPairStateWithIt()
    {
        var (service, client, state) = await ConnectedAsync();
        await using var _s = service;
        await using var _c = client;
        using var _st = state;

        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        state.Changed += () =>
        {
            if (state.Pods.Count == 0)
            {
                changed.TrySetResult();
            }
        };

        await service.PublishAsync(PipeEventNames.PodRemoved, new RemovedInfo("POD-1"));

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(state.FindPair("POD-1"));
    }

    [Fact]
    public async Task DashboardSeesOnlyPodsWithALiveLink()
    {
        var (service, client, state) = await ConnectedAsync();
        await using var _s = service;
        await using var _c = client;
        using var _st = state;

        var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        state.Changed += () =>
        {
            if (state.FindPod("POD-1")?.Status == PodStatus.Disconnected)
            {
                updated.TrySetResult();
            }
        };

        await service.PublishAsync(PipeEventNames.PodChanged, Fixtures.Pod(status: PodStatus.Disconnected));

        await updated.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(state.LivePods);
        Assert.Single(state.Pods);
    }
}
