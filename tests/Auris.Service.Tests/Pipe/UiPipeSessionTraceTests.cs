using System.Text;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Service.Commands;
using Auris.Service.Pipe;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Service.Tests.Pipe;

/// <summary>
/// docs/service/20-trace-stream.md §20.6 — what a session does with trace lines it cannot keep up with. Driven directly on
/// a <see cref="UiPipeSession"/> over a stream the test holds shut, because the condition is a full outbound queue,
/// and a real pipe client drains far too quickly to reach it on purpose.
/// </summary>
public class UiPipeSessionTraceTests
{
    private const int OutboundCapacity = 1024; // UiPipeSession's own bound

    [Fact]
    public async Task AFullQueue_DropsTheNewestTraceLines_AndReportsTheCountBeforeTheNextOne()
    {
        var stream = new GatedStream();
        var session = new UiPipeSession(stream, new TestCaller(), new NoDispatcher(), NullLogger.Instance);
        var run = session.RunAsync(CancellationToken.None);

        // The writer takes one line and blocks writing it, so the queue behind it is exactly the capacity.
        session.EnqueueTrace("t0");
        await stream.WriteEntered.WaitAsync(TimeSpan.FromSeconds(5));
        for (var i = 1; i <= OutboundCapacity; i++)
        {
            session.EnqueueTrace($"t{i}");
        }

        // Five more find no room. A state event in the same position would disconnect the session; these must not.
        for (var i = 0; i < 5; i++)
        {
            session.EnqueueTrace($"lost{i}");
        }

        Assert.True(session.TryEnqueue("probe") is false, "the queue should still be full");

        stream.Open();
        await stream.WaitForLineAsync($"t{OutboundCapacity}");
        session.EnqueueTrace("last");
        await stream.WaitForLineAsync("last");

        var lines = stream.Lines;
        Assert.DoesNotContain(lines, l => l.StartsWith("lost", StringComparison.Ordinal));

        // Everything that was queued arrived in order: nothing at the head was sacrificed to make room.
        Assert.Equal(Enumerable.Range(0, OutboundCapacity + 1).Select(i => $"t{i}"), lines.Take(OutboundCapacity + 1));

        var marker = JsonDocument.Parse(lines[^2]).RootElement;
        Assert.Equal(PipeEventNames.TraceDropped, marker.GetProperty("event").GetString());
        Assert.Equal(5, marker.GetProperty("data").GetProperty("count").GetInt32());
        Assert.Equal("last", lines[^1]);

        await session.CloseAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task NoMarker_WhenNothingWasDropped()
    {
        var stream = new GatedStream();
        stream.Open();
        var session = new UiPipeSession(stream, new TestCaller(), new NoDispatcher(), NullLogger.Instance);
        var run = session.RunAsync(CancellationToken.None);

        session.EnqueueTrace("a");
        session.EnqueueTrace("b");
        await stream.WaitForLineAsync("b");

        Assert.Equal(["a", "b"], stream.Lines);

        await session.CloseAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class NoDispatcher : ICommandDispatcher
    {
        public Task<CommandResult> DispatchAsync(ParsedCommand command, ICommandCaller caller, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No command is sent in these tests.");
    }

    /// <summary>A client that never sends anything and whose receive side stays shut until <see cref="Open"/>.</summary>
    private sealed class GatedStream : Stream
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _writeEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _lock = new();
        private readonly StringBuilder _received = new();
        private readonly List<(string Line, TaskCompletionSource Waiter)> _waiters = [];

        public Task WriteEntered => _writeEntered.Task;

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lock)
                {
                    return _received.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
                }
            }
        }

        public void Open() => _gate.TrySetResult();

        public Task WaitForLineAsync(string line)
        {
            lock (_lock)
            {
                if (Lines.Contains(line))
                {
                    return Task.CompletedTask;
                }

                var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((line, waiter));
                return waiter.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _writeEntered.TrySetResult();
            await _gate.Task.WaitAsync(cancellationToken);
            lock (_lock)
            {
                _received.Append(Encoding.UTF8.GetString(buffer.Span));
                var lines = Lines;
                for (var i = _waiters.Count - 1; i >= 0; i--)
                {
                    if (lines.Contains(_waiters[i].Line))
                    {
                        _waiters[i].Waiter.TrySetResult();
                        _waiters.RemoveAt(i);
                    }
                }
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer, offset, count).GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
