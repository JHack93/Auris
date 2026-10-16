using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Client;

/// <summary>
/// One connected session on Service's single named pipe (docs/root/05-interoperability.md §5.2): newline-delimited JSON envelopes,
/// responses correlated back to their request by <c>id</c>, unsolicited events handed to a callback. It owns no
/// policy — reconnecting, rehydrating and the typed command surface all belong to <see cref="NexusClient"/>; this
/// type only knows how to talk on a pipe that is currently up, and how to fail cleanly when it isn't.
/// </summary>
internal sealed class NexusPipeConnection : IAsyncDisposable
{
    private readonly NamedPipeClientStream _stream;
    private readonly Action<PipeEvent> _onEvent;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<PipeResponse>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private StreamWriter? _writer;
    private Task _readLoop = Task.CompletedTask;
    private long _nextId;
    private ConnectionRejectedInfo? _rejection;
    private int _disposed;

    private readonly TimeSpan _stopWait;

    public NexusPipeConnection(string pipeName, Action<PipeEvent> onEvent, ILogger logger, TimeSpan? stopWait = null)
    {
        _stopWait = stopWait ?? TimeSpan.FromSeconds(2);
        _stream = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        _onEvent = onEvent;
        _logger = logger;
    }

    /// <summary>Completes when the session ends, for any reason — a drop, a Service restart, or a local dispose.</summary>
    public Task Closed => _closed.Task;

    public bool IsOpen => _stream.IsConnected && !_cts.IsCancellationRequested;

    public async Task OpenAsync(TimeSpan connectTimeout, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(connectTimeout);
        await _stream.ConnectAsync(timeout.Token);

        _writer = new StreamWriter(_stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true)
        {
            NewLine = "\n",
            AutoFlush = false,
        };

        _readLoop = ReadLoopAsync(_cts.Token);

        // JSON for this connection's whole lifetime (docs/nexus/04-communication.md §4), sent once at connect. Written
        // raw rather than as an envelope, so its reply carries no id and the read loop discards it as a response
        // nobody asked for — which is what we want, since there is nothing in it to act on either way.
        await SendRawAsync("mode --output json", cancellationToken);
    }

    public async Task<PipeResponse> SendAsync(string command, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextId).ToString();
        var slot = new TaskCompletionSource<PipeResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = slot;

        try
        {
            var line = JsonSerializer.Serialize(new PipeRequest(id, command), PipeProtocol.JsonOptions);
            await SendRawAsync(line, cancellationToken);
            using var registration = cancellationToken.Register(() => slot.TrySetCanceled(cancellationToken));
            return await slot.Task;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task SendRawAsync(string line, CancellationToken cancellationToken)
    {
        if (_writer is null)
        {
            throw new InvalidOperationException("Connection is not open.");
        }

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await _writer.WriteLineAsync(line.AsMemory(), cancellationToken);
            await _writer.FlushAsync(cancellationToken);
        }
        catch (IOException ex)
        {
            // A refused connection fails its first write, but Service wrote its reason before closing
            // (docs/service/10-security.md §10.1): let the read loop reach it, so the caller learns why, not just that.
            await _closed.Task.WaitAsync(_stopWait, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (_rejection is { } rejection)
            {
                throw new NexusConnectionRejectedException(rejection, ex);
            }

            throw;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        Exception? fault = null;
        try
        {
            using var reader = new StreamReader(_stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    break;
                }

                Dispatch(line);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            fault = ex;
        }
        catch (Exception ex)
        {
            fault = ex;
            _logger.LogWarning(ex, "Pipe read loop faulted");
        }
        finally
        {
            FailPending(_rejection is { } rejection
                ? new NexusConnectionRejectedException(rejection, fault)
                : fault ?? new NexusConnectionLostException("The connection to Auris Service was closed."));
            _closed.TrySetResult();
        }
    }

    private void Dispatch(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith('{'))
        {
            // The text-mode acknowledgement of the `mode --output json` handshake, and nothing else after it.
            return;
        }

        JsonElement root;
        try
        {
            root = JsonDocument.Parse(line).RootElement.Clone();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Discarding malformed line from Auris Service");
            return;
        }

        var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
        switch (type)
        {
            case PipeMessageTypes.Response:
                var response = root.Deserialize<PipeResponse>(PipeProtocol.JsonOptions);
                if (response?.Id is { } id && _pending.TryRemove(id, out var slot))
                {
                    slot.TrySetResult(response);
                }
                else
                {
                    _logger.LogDebug("Response with no matching request: {Line}", line);
                }

                break;

            case PipeMessageTypes.Event:
                var @event = root.Deserialize<PipeEvent>(PipeProtocol.JsonOptions);
                if (@event?.Event == PipeEventNames.ConnectionRejected)
                {
                    // Service's last word on this connection, not state: it ends the session rather than updating a mirror.
                    _rejection = root.GetProperty("data").Deserialize<ConnectionRejectedInfo>(PipeProtocol.JsonOptions);
                    _logger.LogWarning("Auris Service refused the connection: {Reason}", _rejection?.Message);
                }
                else if (@event is not null)
                {
                    _onEvent(@event);
                }

                break;

            default:
                _logger.LogDebug("Ignoring envelope of unknown type '{Type}'", type);
                break;
        }
    }

    private void FailPending(Exception exception)
    {
        foreach (var key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out var slot))
            {
                slot.TrySetException(exception);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Idempotent: the client's supervisor disposes a dropped connection while NexusClient.DisposeAsync may be
        // disposing the very same one on shutdown, and the second call used to hit an already-disposed CTS.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _cts.CancelAsync();
        try
        {
            await _readLoop.WaitAsync(_stopWait);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
        }

        // A StreamWriter flushes on dispose, and disposing a connection whose pipe has already gone is exactly what
        // this method is for — a write cut short by the drop can leave bytes in its buffer, and flushing them into a
        // closed pipe throws. There is nothing left to deliver them to, so the failure is the expected outcome, not
        // an error (it escaped NexusClient.DisposeAsync intermittently in the reconnect tests).
        try
        {
            _writer?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }

        await _stream.DisposeAsync();
        _writeLock.Dispose();
        _cts.Dispose();
        _closed.TrySetResult();
    }
}

/// <summary>Raised on a call that was in flight, or attempted, while the pipe was not up.</summary>
public class NexusConnectionLostException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Service refused the connection and said why (docs/service/10-security.md §10.1).</summary>
public sealed class NexusConnectionRejectedException(ConnectionRejectedInfo rejection, Exception? inner = null)
    : NexusConnectionLostException(rejection.Message, inner)
{
    public ConnectionRejectedInfo Rejection { get; } = rejection;
}
