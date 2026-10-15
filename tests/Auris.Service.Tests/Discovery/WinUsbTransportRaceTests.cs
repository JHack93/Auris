using System.Diagnostics;
using System.Runtime.Versioning;
using System.Threading.Channels;
using Auris.Service.Discovery.Usb;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace Auris.Service.Tests.Discovery;

/// <summary>
/// The orderings of completion, cancellation and close in <see cref="WinUsbPodTransport"/> that hardware cannot be made
/// to produce on demand — above all a transfer completing after <c>CancelIoEx</c>, during disposal. The transport runs
/// for real over a fake <see cref="IWinUsbPipes"/>: its <see cref="NativeOverlapped"/>s are genuine, allocated from a
/// handle bound to a temp file, and each completion is delivered through the same entry point the completion port uses.
/// </summary>
[SupportedOSPlatform("windows8.0")]
public sealed class WinUsbTransportRaceTests : IDisposable
{
    private static readonly TimeSpan Drain = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private readonly FakeWinUsbPipes _pipes = new();
    private readonly WinUsbPodTransport _transport;
    private readonly Queue<TimeSpan> _drains = new(); // per-wait bounds a test sets; Drain once they run out

    public WinUsbTransportRaceTests()
    {
        _transport = new WinUsbPodTransport(
            _pipes.File, _pipes, maxPacketSizeIn: 64, TimeSpan.FromSeconds(1), NullLogger.Instance, "RACE-1", () => _drains.TryDequeue(out var drain) ? drain : Drain);
    }

    public void Dispose() => _pipes.File.Dispose();

    [Fact]
    public async Task CompletionAfterTheCancel_DuringDispose_ClosesTheReadAndReleasesTheBoundHandle()
    {
        var read = _transport.ReadFrameAsync(new byte[64], CancellationToken.None).AsTask();
        var overlapped = await _pipes.NextSubmissionAsync();

        var dispose = _transport.DisposeAsync().AsTask();
        Assert.Equal(1, _pipes.CancelAllCalls);

        Complete(overlapped, WIN32_ERROR.ERROR_OPERATION_ABORTED);

        Assert.Equal(0, await read.WaitAsync(Wait));
        await dispose.WaitAsync(Wait);
        Assert.True(_pipes.Closed);
        Assert.True(_transport.BoundReleased);
    }

    [Fact]
    public async Task CompletionAfterTheFirstDrainWait_BeforeTheSecond_StillReleasesTheBoundHandle()
    {
        // The second wait gets the long bound: with Drain it could expire under load before the completion below arrives.
        _drains.Enqueue(Drain);
        _drains.Enqueue(Wait);
        var read = _transport.ReadFrameAsync(new byte[64], CancellationToken.None).AsTask();
        var overlapped = await _pipes.NextSubmissionAsync();

        var dispose = _transport.DisposeAsync().AsTask();
        await _pipes.ClosedSignal.WaitAsync(Wait); // the first wait timed out and the handles were closed
        Assert.False(dispose.IsCompleted);

        Complete(overlapped, WIN32_ERROR.ERROR_OPERATION_ABORTED);

        Assert.Equal(0, await read.WaitAsync(Wait));
        await dispose.WaitAsync(Wait);
        Assert.True(_transport.BoundReleased);
    }

    [Fact]
    public async Task NoCompletionWithinEitherWait_LeaksTheBoundHandle_AndALateCompletionIsHarmless()
    {
        var read = _transport.ReadFrameAsync(new byte[64], CancellationToken.None).AsTask();
        var overlapped = await _pipes.NextSubmissionAsync();

        var clock = Stopwatch.StartNew();
        await _transport.DisposeAsync().AsTask().WaitAsync(Wait);
        Assert.True(clock.Elapsed >= 2 * Drain - TimeSpan.FromMilliseconds(30), $"disposed after {clock.Elapsed}");
        Assert.False(_transport.BoundReleased); // freeing it with a completion outstanding would crash that callback

        Complete(overlapped, WIN32_ERROR.ERROR_OPERATION_ABORTED);
        Assert.Equal(0, await read.WaitAsync(Wait));
    }

    [Fact]
    public async Task QueryRemove_ThenTheReadersTokenIsCancelled_DoesNotThrow()
    {
        using var cancellation = new CancellationTokenSource();
        var read = _transport.ReadFrameAsync(new byte[64], cancellation.Token).AsTask();
        var overlapped = await _pipes.NextSubmissionAsync();

        _transport.CloseForQueryRemove();
        Assert.True(_pipes.Closed);

        // The session tearing down cancels its token; the handle it would cancel on is already closed.
        cancellation.Cancel();
        Assert.Equal(0, _pipes.CancelCalls);

        Complete(overlapped, WIN32_ERROR.ERROR_OPERATION_ABORTED);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(Wait));

        await _transport.DisposeAsync().AsTask().WaitAsync(Wait);
        Assert.True(_transport.BoundReleased);
    }

    [Fact]
    public async Task WriteThatSucceedsAsItIsCancelled_SurfacesTheCancellation_AndLeaksNothing()
    {
        using var cancellation = new CancellationTokenSource();
        var frame = new byte[5];
        var write = _transport.WriteFrameAsync(frame, cancellation.Token).AsTask();
        var overlapped = await _pipes.NextSubmissionAsync();

        cancellation.Cancel();
        Assert.Equal(1, _pipes.CancelCalls);
        Complete(overlapped, WIN32_ERROR.ERROR_SUCCESS, (uint)frame.Length);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write.WaitAsync(Wait));

        await _transport.DisposeAsync().AsTask().WaitAsync(Wait);
        Assert.True(_transport.BoundReleased); // nothing in flight, so the first wait drained at once
    }

    [Fact]
    public async Task SynchronousSubmitFailure_FinishesTheTransferAtOnce()
    {
        _pipes.SubmitResult = WIN32_ERROR.ERROR_GEN_FAILURE; // one of the codes a surprise removal returns (docs/service/22-first-real-pod-run.md §22.2 finding 4)

        Assert.Equal(0, await _transport.ReadFrameAsync(new byte[64], CancellationToken.None).AsTask().WaitAsync(Wait));

        await _transport.DisposeAsync().AsTask().WaitAsync(Wait);
        Assert.True(_transport.BoundReleased);
    }

    private static unsafe void Complete(nint overlapped, WIN32_ERROR error, uint bytes = 0) =>
        WinUsbPodTransport.Complete((uint)error, bytes, (NativeOverlapped*)overlapped);

    /// <summary>
    /// Records submissions instead of starting them, so a test completes each one when it chooses. After
    /// <see cref="Close"/> it throws from the cancel calls exactly as the real <c>CancelIoEx</c> overload does on a
    /// disposed <see cref="SafeHandle"/> (<c>DangerousAddRef</c>).
    /// </summary>
    private sealed unsafe class FakeWinUsbPipes : IWinUsbPipes
    {
        private readonly Channel<nint> _submissions = Channel.CreateUnbounded<nint>();
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Opened the way WinUsbPodDeviceOpener opens a Pod: File.OpenHandle would bind an asynchronous handle to the
        // thread pool itself, leaving nothing for the transport to bind.
        public SafeFileHandle File { get; } = PInvoke.CreateFile(
            Path.Combine(Path.GetTempPath(), $"auris-winusb-race-{Guid.NewGuid():N}.tmp"),
            0x80000000 | 0x40000000, // GENERIC_READ | GENERIC_WRITE
            FILE_SHARE_MODE.FILE_SHARE_NONE,
            null,
            FILE_CREATION_DISPOSITION.CREATE_NEW,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OVERLAPPED | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_DELETE_ON_CLOSE,
            null);

        public WIN32_ERROR SubmitResult { get; set; } = WIN32_ERROR.ERROR_IO_PENDING;

        public int CancelAllCalls { get; private set; }

        public int CancelCalls { get; private set; }

        public bool Closed => _closed.Task.IsCompleted;

        public Task ClosedSignal => _closed.Task;

        public Task<nint> NextSubmissionAsync() => _submissions.Reader.ReadAsync().AsTask().WaitAsync(Wait);

        public WIN32_ERROR Submit(PodPipe pipe, byte* data, uint length, NativeOverlapped* overlapped)
        {
            if (SubmitResult == WIN32_ERROR.ERROR_IO_PENDING)
            {
                _submissions.Writer.TryWrite((nint)overlapped);
            }

            return SubmitResult;
        }

        public void CancelAll()
        {
            ThrowIfClosed();
            CancelAllCalls++;
        }

        public void Cancel(NativeOverlapped* overlapped)
        {
            ThrowIfClosed();
            CancelCalls++;
        }

        public void Close()
        {
            File.Dispose();
            _closed.TrySetResult();
        }

        private void ThrowIfClosed() => ObjectDisposedException.ThrowIf(Closed, File);
    }
}
