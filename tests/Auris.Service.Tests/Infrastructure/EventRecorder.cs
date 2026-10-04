using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Service.Pipe;

namespace Auris.Service.Tests.Infrastructure;

/// <summary>
/// An in-process JSON-mode "client" of UI Pipe Registry. Lets tests await Orchestrator-side state changes through
/// the same broadcast path Auris Nexus will use, without polling.
/// </summary>
public sealed class EventRecorder : IUiPipeClient
{
    private readonly Lock _gate = new();
    private readonly List<JsonElement> _events = [];
    private readonly List<(int From, Func<JsonElement, bool> Predicate, TaskCompletionSource<JsonElement> Waiter)> _waiters = [];

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>A caller with this recorder's session id, so a `trace` it sends subscribes this recorder (docs/service/20-trace-stream.md §20.4).</summary>
    public TestCaller AsCaller() => new(Id);

    /// <summary>Every recorded event of this name from <paramref name="after"/> on, in arrival order.</summary>
    public IReadOnlyList<JsonElement> All(string eventName, int after = 0)
    {
        lock (_gate)
        {
            return _events.Skip(after).Where(e => e.GetProperty("event").GetString() == eventName).ToArray();
        }
    }

    /// <summary>Every recorded event whose name starts with <c>trace-</c>, in arrival order, as (name, data) pairs.</summary>
    public IReadOnlyList<(string Event, JsonElement Data)> Trace(int after = 0)
    {
        lock (_gate)
        {
            return _events.Skip(after)
                .Where(e => e.GetProperty("event").GetString()!.StartsWith("trace-", StringComparison.Ordinal))
                .Select(e => (e.GetProperty("event").GetString()!, e.GetProperty("data")))
                .ToArray();
        }
    }

    public PipeOutputMode Mode => PipeOutputMode.Json;

    /// <summary>Position to pass as <c>after</c> so a wait ignores everything that already happened.</summary>
    public int Mark()
    {
        lock (_gate)
        {
            return _events.Count;
        }
    }

    public bool TryEnqueue(string line)
    {
        var element = JsonDocument.Parse(line).RootElement.Clone();
        lock (_gate)
        {
            _events.Add(element);
            for (var i = _waiters.Count - 1; i >= 0; i--)
            {
                if (_waiters[i].Predicate(element))
                {
                    _waiters[i].Waiter.TrySetResult(element);
                    _waiters.RemoveAt(i);
                }
            }
        }

        return true;
    }

    /// <summary>Trace lines land in the same list as everything else, so a test awaits them the same way.</summary>
    public void EnqueueTrace(string line) => TryEnqueue(line);

    public Task CloseAsync() => Task.CompletedTask;

    public Task<JsonElement> WaitForAsync(string eventName, Func<JsonElement, bool>? dataPredicate = null, int after = 0)
    {
        bool Matches(JsonElement e) =>
            e.GetProperty("event").GetString() == eventName
            && (dataPredicate is null || (e.TryGetProperty("data", out var data) && dataPredicate(data)));

        lock (_gate)
        {
            for (var i = after; i < _events.Count; i++)
            {
                if (Matches(_events[i]))
                {
                    return Task.FromResult(_events[i]);
                }
            }

            var waiter = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((after, Matches, waiter));
            return waiter.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>As <see cref="WaitForAsync"/>, but returns the event's <c>data</c> rather than its envelope.</summary>
    public async Task<JsonElement> WaitForDataAsync(string eventName, Func<JsonElement, bool>? dataPredicate = null, int after = 0) =>
        (await WaitForAsync(eventName, dataPredicate, after)).GetProperty("data");

    public Task<JsonElement> WaitForPodStatusAsync(string serial, PodStatus status, int after = 0)
    {
        var expected = JsonNamingPolicy.KebabCaseLower.ConvertName(status.ToString());
        return WaitForAsync(
            PipeEventNames.PodChanged,
            d => d.GetProperty("serial").GetString() == serial && d.GetProperty("status").GetString() == expected,
            after);
    }
}
