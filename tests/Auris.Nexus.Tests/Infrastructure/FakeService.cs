using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Auris.Contracts.Pipe;

namespace Auris.Nexus.Tests.Infrastructure;

/// <summary>
/// A stand-in for Auris Service on a real named pipe: same framing, same envelopes, same text-then-JSON mode
/// handshake. Deliberately a real pipe rather than an in-memory stream — the thing worth testing about
/// <c>NexusClient</c> is how it behaves when a pipe drops, which only a pipe can actually do.
/// </summary>
public sealed class FakeService : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Func<string, object?>> _handlers = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private readonly List<string> _received = [];
    private readonly Lock _gate = new();
    private NamedPipeServerStream? _stream;
    private StreamWriter? _writer;
    private Task _accept = Task.CompletedTask;

    public FakeService(string? pipeName = null) => PipeName = pipeName ?? $"Auris.Nexus.Tests.{Guid.NewGuid():N}";

    public string PipeName { get; }

    /// <summary>Command lines as they arrived on the wire — the assertion surface for quoting and ordering.</summary>
    public IReadOnlyList<string> Received
    {
        get
        {
            lock (_gate)
            {
                return [.. _received];
            }
        }
    }

    public TaskCompletionSource ClientConnected { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Answers <paramref name="verb"/> with <c>ok</c> and the payload the handler returns for that line.</summary>
    public FakeService On(string verb, Func<string, object?> handler)
    {
        _handlers[verb] = handler;
        return this;
    }

    public FakeService On(string verb, object? data) => On(verb, _ => data);

    /// <summary>What a handler returns to answer with a status other than ok, as Service refuses a command.</summary>
    public sealed record Refusal(CommandStatus Status, string Message);

    /// <summary>When set, every connection is refused as Service refuses one: this one line, then the pipe closes.</summary>
    public ConnectionRejectedInfo? Rejection { get; set; }

    public void Start() => _accept = AcceptLoopAsync(_cts.Token);

    /// <summary>Pushes an unsolicited event, as Service does for every state change.</summary>
    public Task PublishAsync(string name, object? data) =>
        WriteAsync(JsonSerializer.Serialize(new PipeEvent(name, data), PipeProtocol.JsonOptions));

    /// <summary>Drops the connection the way a Service restart or crash does, and listens again for the reconnect.</summary>
    public void DropConnection()
    {
        ClientConnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _stream?.Dispose();
        _stream = null;
        _writer = null;
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var stream = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try
            {
                await stream.WaitForConnectionAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException)
            {
                await stream.DisposeAsync();
                return;
            }

            _stream = stream;
            _writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
            ClientConnected.TrySetResult();

            if (Rejection is { } rejection)
            {
                await PublishAsync(PipeEventNames.ConnectionRejected, rejection);
                _stream = null;
                _writer = null;
                await stream.DisposeAsync();
                continue;
            }

            try
            {
                await ServeAsync(stream, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
            }
            finally
            {
                await stream.DisposeAsync();
            }
        }
    }

    private async Task ServeAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                return;
            }

            string? id = null;
            var command = line;
            if (line.TrimStart().StartsWith('{'))
            {
                var request = JsonSerializer.Deserialize<PipeRequest>(line, PipeProtocol.JsonOptions)!;
                id = request.Id;
                command = request.Command;
            }

            lock (_gate)
            {
                _received.Add(command);
            }

            if (command.StartsWith("mode", StringComparison.OrdinalIgnoreCase))
            {
                // Answered in text mode, exactly as Service does: the switch applies from the next line on.
                await WriteAsync("Output mode: json.");
                continue;
            }

            var verb = command.Split(' ', 2)[0];
            var answer = _handlers.TryGetValue(verb, out var handler) ? handler(command) : null;
            var response = handler is null
                ? new PipeResponse(id, CommandStatus.UnknownCommand, $"Unknown command '{verb}'.", null)
                : answer is Refusal refusal
                    ? new PipeResponse(id, refusal.Status, refusal.Message, null)
                    : new PipeResponse(id, CommandStatus.Ok, null, answer);

            await WriteAsync(JsonSerializer.Serialize(response, PipeProtocol.JsonOptions));
        }
    }

    private async Task WriteAsync(string line)
    {
        var writer = _writer;
        if (writer is null)
        {
            return;
        }

        await writer.WriteLineAsync(line);
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        _stream?.Dispose();
        try
        {
            await _accept.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
        }

        _cts.Dispose();
    }
}
