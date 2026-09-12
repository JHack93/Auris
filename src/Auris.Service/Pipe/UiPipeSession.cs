using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Auris.Contracts.Pipe;
using Auris.Service.Commands;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Pipe;

/// <summary>
/// One connected client (src/Auris.Service/CLAUDE.md §3.10): its own reader loop and its own outbound queue, so a
/// slow client never blocks anyone else. Works over any duplex <see cref="Stream"/>; the named pipe specifics
/// (authorization, impersonation) are supplied from outside.
/// </summary>
public sealed class UiPipeSession : IUiPipeClient
{
    private const int OutboundCapacity = 1024;

    private readonly Stream _stream;
    private readonly ICommandCaller _caller;
    private readonly ICommandDispatcher _dispatcher;
    private readonly ILogger _logger;
    private readonly Channel<string> _outbound = Channel.CreateBounded<string>(
        new BoundedChannelOptions(OutboundCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly CancellationTokenSource _cts = new();
    private volatile int _mode = (int)PipeOutputMode.Text;
    private Task _writer = Task.CompletedTask;

    public UiPipeSession(Stream stream, ICommandCaller caller, ICommandDispatcher dispatcher, ILogger logger)
    {
        _stream = stream;
        _caller = caller;
        _dispatcher = dispatcher;
        _logger = logger;
    }

    public Guid Id { get; } = Guid.NewGuid();

    public PipeOutputMode Mode => (PipeOutputMode)_mode;

    public bool TryEnqueue(string line) => _outbound.Writer.TryWrite(line);

    /// <summary>Stops reading, flushes what is already queued (e.g. the final service-stopping event), then closes.</summary>
    public async Task CloseAsync()
    {
        _outbound.Writer.TryComplete();
        await Task.WhenAny(_writer, Task.Delay(TimeSpan.FromSeconds(2)));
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
                await writer.WaitAsync(TimeSpan.FromSeconds(2));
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
        var reader = new BoundedLineReader(_stream, PipeProtocol.MaxLineBytes);
        while (true)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(ct);
            }
            catch (InvalidDataException ex)
            {
                // Framing is lost; answer once and drop the connection (§10.4).
                await EnqueueAsync(Format(null, CommandResult.Error(CommandStatus.InvalidArguments, ex.Message)), ct);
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

            var (requestId, commandLine, parseError) = Unwrap(line);
            if (parseError is not null)
            {
                await EnqueueAsync(Format(requestId, CommandResult.Error(CommandStatus.InvalidArguments, parseError)), ct);
                continue;
            }

            await EnqueueAsync(Format(requestId, await ExecuteAsync(commandLine!, ct)), ct);

            if (commandLine!.Trim().Equals("exit", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
    }

    private async Task<CommandResult> ExecuteAsync(string commandLine, CancellationToken ct)
    {
        if (!CommandParser.TryParse(commandLine, out var command, out var error))
        {
            return CommandResult.Error(CommandStatus.InvalidArguments, error);
        }

        // Session-local verbs: they concern this connection only and never reach the Orchestrator.
        switch (command.Verb)
        {
            case "exit":
                return CommandResult.Ok(message: "Bye.");

            case "mode":
                // Provisional choice for the open negotiation item (§14): one session-level switch.
                var requested = command.Get("output") ?? command.Get("set");
                if (requested is not null && Enum.TryParse<PipeOutputMode>(requested, ignoreCase: true, out var mode) && Enum.IsDefined(mode))
                {
                    _mode = (int)mode;
                    return CommandResult.Ok(message: $"Output mode: {mode.ToString().ToLowerInvariant()}.");
                }

                return CommandResult.Error(CommandStatus.InvalidArguments, "Usage: mode --output <text|json>");
        }

        try
        {
            return await _dispatcher.DispatchAsync(command, _caller, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Dispatch failed for '{Verb}'", command.Verb);
            return CommandResult.Error(CommandStatus.Failed, ex.Message);
        }
    }

    private (string? RequestId, string? CommandLine, string? Error) Unwrap(string line)
    {
        var trimmed = line.TrimStart();
        if (!trimmed.StartsWith('{'))
        {
            return (null, line, null);
        }

        try
        {
            var request = JsonSerializer.Deserialize<PipeRequest>(trimmed, PipeProtocol.JsonOptions);
            return request?.Command is { Length: > 0 }
                ? (request.Id, request.Command, null)
                : (request?.Id, null, "Request envelope has no 'command'.");
        }
        catch (JsonException ex)
        {
            return (null, null, $"Malformed JSON request: {ex.Message}");
        }
    }

    private string Format(string? requestId, CommandResult result) =>
        Mode == PipeOutputMode.Json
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
