using System.Collections.Concurrent;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Service.Diagnostics;
using Auris.Service.Orchestration;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Pipe;

/// <summary>What UI Pipe Registry needs from a connected client.</summary>
public interface IUiPipeClient
{
    Guid Id { get; }

    PipeOutputMode Mode { get; }

    /// <summary>Non-blocking. False means the client could not keep up and is being disconnected.</summary>
    bool TryEnqueue(string line);

    /// <summary>
    /// A trace line (docs/service/20-trace-stream.md §20.6). Unlike <see cref="TryEnqueue"/>, failing to keep up is not fatal: the line is dropped and
    /// counted, and the count is delivered as a marker before the next one that fits.
    /// </summary>
    void EnqueueTrace(string line);

    Task CloseAsync();
}

/// <summary>
/// Registry and broadcaster of connected UI Pipe Sessions (docs/service/03-macro-architecture.md §3.11). Called from the
/// Pipe Listener (register), sessions (unregister) and the Orchestrator (broadcast) — hence concurrent collections.
/// </summary>
public sealed class UiPipeRegistry(TraceSubscriptions subscriptions, IOrchestratorInbox inbox, ILogger<UiPipeRegistry> logger)
    : IEventBroadcaster, ITraceBroadcaster
{
    private readonly ConcurrentDictionary<Guid, IUiPipeClient> _clients = new();

    public int Count => _clients.Count;

    public void Register(IUiPipeClient client) => _clients[client.Id] = client;

    public void Unregister(Guid id)
    {
        if (!_clients.TryRemove(id, out _))
        {
            return; // a slow client is unregistered, then its session ends and unregisters again
        }

        inbox.Post(new PipeClientDisconnected(id)); // docs/root/05-interoperability.md §5.8: a killed Nexus must not keep the Pod-setup lock

        // docs/service/20-trace-stream.md §20.4: a dev terminal that was killed rather than closed must not leave its pairs tracing for nobody.
        subscriptions.RemoveSession(id);
    }

    /// <summary>
    /// docs/service/20-trace-stream.md §20.6: delivered only to sessions that asked for this pair at this level or above, so a session watching at
    /// <c>semantic</c> is never handed raw frames because another session asked for them. A session that cannot keep
    /// up is *not* disconnected — dropping a dev terminal during the exact burst it is there to observe is the worst
    /// available outcome, and unlike a state event a missed trace line cannot leave a client's model diverged.
    /// </summary>
    public void BroadcastTrace(string serial, TraceLevel level, string eventName, object data)
    {
        string? line = null;
        foreach (var client in _clients.Values)
        {
            if (client.Mode != PipeOutputMode.Json || !subscriptions.ShouldReceive(client.Id, serial, level))
            {
                continue;
            }

            line ??= JsonSerializer.Serialize(new PipeEvent(eventName, data), PipeProtocol.JsonOptions);
            client.EnqueueTrace(line);
        }
    }

    public void Broadcast(string eventName, object? data)
    {
        string? line = null;
        foreach (var client in _clients.Values)
        {
            if (client.Mode != PipeOutputMode.Json)
            {
                continue; // docs/service/05-command-surface.md §5: only structured-mode connections receive events
            }

            line ??= JsonSerializer.Serialize(new PipeEvent(eventName, data), PipeProtocol.JsonOptions);
            if (!client.TryEnqueue(line))
            {
                logger.LogWarning("Pipe client {ClientId} is not draining its queue; disconnecting", client.Id);
                Unregister(client.Id);
                _ = client.CloseAsync();
            }
        }
    }

    public void SendTo(Guid clientId, string eventName, object? data)
    {
        if (!_clients.TryGetValue(clientId, out var client) || client.Mode != PipeOutputMode.Json)
        {
            return;
        }

        if (!client.TryEnqueue(JsonSerializer.Serialize(new PipeEvent(eventName, data), PipeProtocol.JsonOptions)))
        {
            logger.LogWarning("Pipe client {ClientId} is not draining its queue; disconnecting", client.Id);
            Unregister(client.Id);
            _ = client.CloseAsync();
        }
    }

    public async Task CloseAllAsync()
    {
        var clients = _clients.Values.ToArray();
        _clients.Clear();
        await Task.WhenAll(clients.Select(c => c.CloseAsync()));
    }
}
