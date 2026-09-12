using System.Collections.Concurrent;
using System.Text.Json;
using Auris.Contracts.Pipe;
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

    Task CloseAsync();
}

/// <summary>
/// Registry and broadcaster of connected UI Pipe Sessions (src/Auris.Service/CLAUDE.md §3.11). Called from the
/// Pipe Listener (register), sessions (unregister) and the Orchestrator (broadcast) — hence concurrent collections.
/// </summary>
public sealed class UiPipeRegistry(ILogger<UiPipeRegistry> logger) : IEventBroadcaster
{
    private readonly ConcurrentDictionary<Guid, IUiPipeClient> _clients = new();

    public int Count => _clients.Count;

    public void Register(IUiPipeClient client) => _clients[client.Id] = client;

    public void Unregister(Guid id) => _clients.TryRemove(id, out _);

    public void Broadcast(string eventName, object? data)
    {
        string? line = null;
        foreach (var client in _clients.Values)
        {
            if (client.Mode != PipeOutputMode.Json)
            {
                continue; // §5: only structured-mode connections receive events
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

    public async Task CloseAllAsync()
    {
        var clients = _clients.Values.ToArray();
        _clients.Clear();
        await Task.WhenAll(clients.Select(c => c.CloseAsync()));
    }
}
