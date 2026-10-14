using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Auris.Contracts.Pipe;
using Auris.Service.Commands;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Pipe;

/// <summary>
/// One connected client (docs/service/03-macro-architecture.md §3.10): its own reader loop and its own outbound queue, so a
/// slow client never blocks anyone else. Works over any duplex <see cref="Stream"/>; the named pipe specifics
/// (authorization, impersonation) are supplied from outside.
/// </summary>
public sealed class UiPipeSession : IUiPipeClient
{
    private readonly Stream _stream;
    private readonly ICommandCaller _caller;
    private readonly ICommandDispatcher _dispatcher;
    private readonly ILogger _logger;
    private readonly PipeSessionLimits _limits;
    private readonly Channel<string> _outbound;
    private readonly CancellationTokenSource _cts = new();
    private volatile int _mode = (int)PipeOutputMode.Text;
    private Task _writer = Task.CompletedTask;
    private int _traceDropped;

    public UiPipeSession(
        Stream stream,
        ICommandCaller caller,
        ICommandDispatcher dispatcher,
        ILogger logger,
        Guid? id = null,
        PipeSessionLimits? limits = null)
    {
        _stream = stream;
        _caller = caller;
        _dispatcher = dispatcher;
        _logger = logger;
        _limits = limits ?? PipeSessionLimits.Default;
        _outbound = Channel.CreateBounded<string>(
            new BoundedChannelOptions(_limits.QueueCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        Id = id ?? Guid.NewGuid();
    }

    public Guid Id { get; }

    public PipeOutputMode Mode => (PipeOutputMode)_mode;

    public bool TryEnqueue(string line) => _outbound.Writer.TryWrite(line);

    /// <summary>
    /// docs/service/20-trace-stream.md §20.6. The outbound queue is one ordered channel shared by responses, state events and trace lines, so
    /// "drop the oldest" would mean discarding whatever is at its head — possibly a response or a state event, which
    /// is precisely the divergence the hard disconnect exists to prevent. Dropping the *newest trace line* is the only
    /// variant that leaves those untouched, and the count is delivered before the next trace line that fits, so a
    /// viewer can render "12 of 15 shown" rather than presenting a partial bracket as a complete one.
    /// </summary>
    public void EnqueueTrace(string line)
    {
        var dropped = Interlocked.Exchange(ref _traceDropped, 0);
        if (dropped > 0)
        {
            var marker = JsonSerializer.Serialize(
                new PipeEvent(PipeEventNames.TraceDropped, new TraceDroppedInfo(dropped)), PipeProtocol.JsonOptions);
            if (!_outbound.Writer.TryWrite(marker))
            {
                // Still full: put the count back so it is reported rather than lost, and drop this line too.
                Interlocked.Add(ref _traceDropped, dropped + 1);
                return;
            }
        }

        if (!_outbound.Writer.TryWrite(line))
        {
            Interlocked.Increment(ref _traceDropped);
        }
    }

    /// <summary>Stops reading, flushes what is already queued (e.g. the final service-stopping event), then closes.</summary>
    public async Task CloseAsync()
    {
        _outbound.Writer.TryComplete();
        await Task.WhenAny(_writer, Task.Delay(_limits.CloseTimeout()));
        try
        {
            await _cts.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // Session already finished on its own.
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
        var ct = linked.Token;
        var writer = _writer = WriteLoopAsync(ct);
        try
        {
            await ReadLoopAsync(ct);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or ChannelClosedException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pipe session {SessionId} faulted", Id);
        }
        finally
        {
            _outbound.Writer.TryComplete();
            try
            {
                // Bounded: a client that never reads (e.g. still blocked writing an overlong line) must not pin the
                // session forever. Disposing the stream below breaks any write still pending.
                await writer.WaitAsync(_limits.CloseTimeout());
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or ChannelClosedException or TimeoutException)
            {
            }

            await _stream.DisposeAsync();
            _cts.Dispose();
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var reader = new BoundedLineReader(_stream, _limits.MaxLineBytes);
        while (true)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(ct);
            }
            catch (InvalidDataException ex)
            {
                // Framing is lost; answer once and drop the connection (docs/service/10-security.md §10.4).
                await EnqueueAsync(Format(null, false, null, CommandResult.Error(CommandStatus.InvalidArguments, ex.Message)), ct);
                return;
            }

            if (line is null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var (requestId, commandLine, isEnvelope, parseError) = Unwrap(line);
            if (parseError is not null)
            {
                await EnqueueAsync(Format(requestId, isEnvelope, null, CommandResult.Error(CommandStatus.InvalidArguments, parseError)), ct);
                continue;
            }

            var (result, outputOverride) = await ExecuteAsync(commandLine!, ct);
            await EnqueueAsync(Format(requestId, isEnvelope, outputOverride, result), ct);

            if (commandLine!.Trim().Equals("exit", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
    }

    private async Task<(CommandResult Result, PipeOutputMode? OutputOverride)> ExecuteAsync(string commandLine, CancellationToken ct)
    {
        if (!CommandParser.TryParse(commandLine, out var command, out var error))
        {
            return (CommandResult.Error(CommandStatus.InvalidArguments, error), null);
        }

        // Session-local verbs: they concern this connection only, are handled here directly, and never reach the
        // Orchestrator — so the reserved --output override below (meant for a single routed command's response)
        // does not apply to them; `mode` in particular already uses --output for its own, different purpose.
        switch (command.Verb)
        {
            case "exit":
                return (CommandResult.Ok(message: "Bye."), null);

            case "mode":
                var requested = command.Get("output") ?? command.Get("set");
                if (requested is not null && Enum.TryParse<PipeOutputMode>(requested, ignoreCase: true, out var mode) && Enum.IsDefined(mode))
                {
                    _mode = (int)mode;
                    return (CommandResult.Ok(message: $"Output mode: {mode.ToString().ToLowerInvariant()}."), null);
                }

                return (CommandResult.Error(CommandStatus.InvalidArguments, "Usage: mode --output <text|json>"), null);
        }

        // --output is a reserved global option (docs/service/05-command-surface.md §5): consumed and stripped here, before routing, so no command's own
        // parser/schema ever sees it — it governs only this single response's format, never the connection's mode.
        PipeOutputMode? outputOverride = null;
        if (command.Options.TryGetValue("output", out var requestedOutput))
        {
            if (requestedOutput is null || !Enum.TryParse<PipeOutputMode>(requestedOutput, ignoreCase: true, out var parsedOverride) || !Enum.IsDefined(parsedOverride))
            {
                return (CommandResult.Error(CommandStatus.InvalidArguments, "--output must be text or json."), null);
            }

            outputOverride = parsedOverride;
            command = command with
            {
                Options = command.Options
                    .Where(kv => !kv.Key.Equals("output", StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            };
        }

#if AURIS_DEV_TOOLS
        // Trace events reach only a connection in JSON mode (docs/service/20-trace-stream.md §20.4). A subscription from a
        // text-mode connection could never deliver anything, so it is refused rather than accepted silently — and
        // --output json does not count: it formats this one response, not the connection.
        if (command.Verb == "trace" && Mode != PipeOutputMode.Json
            && !string.Equals(command.Get("level"), "off", StringComparison.OrdinalIgnoreCase))
        {
            return (CommandResult.Error(CommandStatus.InvalidArguments,
                "Trace events reach only a connection in JSON mode, and this one is in text mode. Run 'mode --output json' first; --output json on this command changes only its reply."),
                outputOverride);
        }
#endif

        try
        {
            return (await _dispatcher.DispatchAsync(command, _caller, ct), outputOverride);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Dispatch failed for '{Verb}'", command.Verb);
            return (CommandResult.Error(CommandStatus.Failed, ex.Message), outputOverride);
        }
    }

    private (string? RequestId, string? CommandLine, bool IsEnvelope, string? Error) Unwrap(string line)
    {
        var trimmed = line.TrimStart();
        if (!trimmed.StartsWith('{'))
        {
            return (null, line, false, null);
        }

        try
        {
            var request = JsonSerializer.Deserialize<PipeRequest>(trimmed, PipeProtocol.JsonOptions);
            return request?.Command is { Length: > 0 }
                ? (request.Id, request.Command, true, null)
                : (request?.Id, null, true, "Request envelope has no 'command'.");
        }
        catch (JsonException ex)
        {
            return (null, null, true, $"Malformed JSON request: {ex.Message}");
        }
    }

    /// <summary>
    /// A JSON envelope request is always answered with a JSON envelope, whatever the connection mode (docs/service/05-command-surface.md §5) — it needs
    /// the response's <c>id</c> to correlate, which the text formatter has no room for. Otherwise the per-command
    /// --output override wins if given, falling back to the connection's own negotiated mode.
    /// </summary>
    private string Format(string? requestId, bool isEnvelope, PipeOutputMode? outputOverride, CommandResult result) =>
        (isEnvelope ? PipeOutputMode.Json : outputOverride ?? Mode) == PipeOutputMode.Json
            ? JsonSerializer.Serialize(new PipeResponse(requestId, result.Status, result.Message, result.Data), PipeProtocol.JsonOptions)
            : TextResponseFormatter.Format(result);

    private ValueTask EnqueueAsync(string line, CancellationToken ct) => _outbound.Writer.WriteAsync(line, ct);

    private async Task WriteLoopAsync(CancellationToken ct)
    {
        await using var writer = new StreamWriter(_stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true)
        {
            NewLine = "\n",
        };

        await foreach (var line in _outbound.Reader.ReadAllAsync(ct))
        {
            await writer.WriteLineAsync(line.AsMemory(), ct);
            if (_outbound.Reader.Count == 0)
            {
                await writer.FlushAsync(ct);
            }
        }

        await writer.FlushAsync(ct);
    }
}

/// <summary>Reads '\n'-terminated UTF-8 lines with a hard upper bound on line length.</summary>
internal sealed class BoundedLineReader(Stream stream, int maxLineBytes)
{
    private readonly byte[] _buffer = new byte[maxLineBytes + 1];
    private int _start;
    private int _end;

    public async ValueTask<string?> ReadLineAsync(CancellationToken ct)
    {
        while (true)
        {
            var newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            if (newline >= 0)
            {
                var line = Decode(_start, newline - _start);
                _start = newline + 1;
                return line;
            }

            if (_start > 0)
            {
                Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
                _end -= _start;
                _start = 0;
            }

            if (_end == _buffer.Length)
            {
                throw new InvalidDataException($"Line exceeds {maxLineBytes} bytes.");
            }

            var read = await stream.ReadAsync(_buffer.AsMemory(_end), ct);
            if (read == 0)
            {
                if (_end == _start)
                {
                    return null;
                }

                var tail = Decode(_start, _end - _start);
                _start = _end = 0;
                return tail;
            }

            _end += read;
        }
    }

    private string Decode(int offset, int count) => Encoding.UTF8.GetString(_buffer, offset, count).TrimEnd('\r');
}

/// <summary>
/// A pipe session's bounds (docs/service/03-macro-architecture.md §3.10, docs/service/15-implementation.md §15.2). The queue capacity and line limit are fixed for the session's life and come
/// from the startup settings — the line limit is mirrored with Nexus and must not change under a live connection; the
/// close timeout is read each time it is used.
/// </summary>
public sealed record PipeSessionLimits(int QueueCapacity, int MaxLineBytes, Func<TimeSpan> CloseTimeout)
{
    public static PipeSessionLimits Default { get; } = new(1024, PipeProtocol.MaxLineBytes, () => TimeSpan.FromSeconds(2));
}
