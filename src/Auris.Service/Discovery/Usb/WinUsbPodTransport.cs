using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Auris.Service.Pods;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using Windows.Win32.Foundation;

namespace Auris.Service.Discovery.Usb;

/// <summary>
/// Control channel over the Pod's Interrupt IN/OUT endpoints (docs/root/05-interoperability.md §5.3). Truly asynchronous: the device handle
/// is opened overlapped and bound to the thread pool's completion port, so no thread is ever blocked on USB I/O (docs/service/04-concurrency.md §4.2).
/// Designed for one concurrent reader and one concurrent writer, which is how PodLink uses it.
/// </summary>
[SupportedOSPlatform("windows8.0")] // holds a DeviceHandleNotification (docs/service/03-macro-architecture.md §3.2); only ever constructed by WinUsbPodDeviceOpener
internal sealed class WinUsbPodTransport : IPodTransport
{
    private static readonly unsafe IOCompletionCallback OnCompletion = Complete;

    private readonly IWinUsbPipes _pipes;
    private readonly ThreadPoolBoundHandle _bound;
    private readonly int _maxPacketSizeIn;

    /// <summary>Bound on each of the two close-drain waits below; read each time the transport closes.</summary>
    private readonly Func<TimeSpan> _closeDrain;

    public static readonly TimeSpan DefaultCloseDrain = TimeSpan.FromSeconds(2);
    private readonly Lock _submitGate = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _inFlight;

    /// <summary>
    /// No further transfers may be submitted and the handles are closed (or about to be). Deliberately distinct from
    /// <see cref="_disposed"/>: a query-remove (docs/service/03-macro-architecture.md §3.2) closes the handles from a PnP callback that cannot wait for the
    /// drain, and the ordinary teardown still has to run afterwards to unregister and free what is left.
    /// </summary>
    private bool _closed;

    private bool _disposed;
    private DeviceHandleNotification? _notification;

    private readonly ILogger _logger;
    private readonly string _serial;

    /// <param name="file">
    /// The overlapped device handle, used here only to bind the thread pool's completion port; every call on it goes
    /// through <paramref name="pipes"/>, which owns it.
    /// </param>
    /// <param name="hasDataChannel">The interface declares the Bulk pair, so <see cref="ReadDataAsync"/>/<see cref="WriteDataAsync"/> work.</param>
    public WinUsbPodTransport(
        SafeFileHandle file, IWinUsbPipes pipes, int maxPacketSizeIn, TimeSpan handshakeTimeout, ILogger logger, string serial, Func<TimeSpan>? closeDrain = null,
        bool hasDataChannel = false)
    {
        _logger = logger;
        _serial = serial;
        _closeDrain = closeDrain ?? (() => DefaultCloseDrain);
        _pipes = pipes;
        _maxPacketSizeIn = maxPacketSizeIn;
        HandshakeTimeout = handshakeTimeout;
        HasDataChannel = hasDataChannel;
        _bound = ThreadPoolBoundHandle.BindHandle(file);
    }

    public TimeSpan HandshakeTimeout { get; }

    public bool HasDataChannel { get; }

    /// <summary>
    /// One Bulk IN packet. The buffer is never more than a packet, so a full-size packet ends the read as a short one does
    /// and the transfer's own length is the reader's business (docs/root/05-interoperability.md §5.3).
    /// </summary>
    public async ValueTask<int> ReadDataAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var packet = buffer[..Math.Min(buffer.Length, Contracts.Protocol.BulkProtocolInfo.PacketSize)];
        while (true)
        {
            if (!TryStart(PodPipe.DataIn, packet, cancellationToken, out var transfer))
            {
                return 0;
            }

            var (error, bytes) = await transfer;
            cancellationToken.ThrowIfCancellationRequested();
            if (error == WIN32_ERROR.ERROR_SUCCESS)
            {
                if (bytes == 0)
                {
                    continue;
                }

                return (int)bytes;
            }

            if (IsClosed(error))
            {
                return 0;
            }

            throw new IOException($"WinUSB Bulk read failed: {error}.", (int)error);
        }
    }

    public async ValueTask WriteDataAsync(ReadOnlyMemory<byte> packet, CancellationToken cancellationToken)
    {
        if (!TryStart(PodPipe.DataOut, MemoryMarshal.AsMemory(packet), cancellationToken, out var transfer))
        {
            throw new IOException("The Pod transport is closed.");
        }

        var (error, bytes) = await transfer;
        cancellationToken.ThrowIfCancellationRequested();
        if (error != WIN32_ERROR.ERROR_SUCCESS)
        {
            throw new IOException($"WinUSB Bulk write failed: {error}.", (int)error);
        }

        if (bytes != packet.Length)
        {
            throw new IOException($"WinUSB wrote {bytes} of {packet.Length} bytes.");
        }
    }

    /// <summary>Whether disposal freed the bound handle, rather than leaking it to an outstanding completion. For tests.</summary>
    internal bool BoundReleased { get; private set; }

    public async ValueTask<int> ReadFrameAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        // Never ask for more than one packet: a full-size packet would otherwise not end the transfer.
        var packet = buffer[..Math.Min(buffer.Length, _maxPacketSizeIn)];
        while (true)
        {
            if (!TryStart(PodPipe.ControlIn, packet, cancellationToken, out var transfer))
            {
                return 0;
            }

            var (error, bytes) = await transfer;
            if (error == WIN32_ERROR.ERROR_SUCCESS)
            {
                if (bytes == 0)
                {
                    continue; // zero-length packet: not a frame
                }

                return (int)bytes;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (IsClosed(error))
            {
                // docs/service/22-first-real-pod-run.md §22.2, finding 4: which of the codes read as "closed" it was is otherwise lost here — the session
                // only learns that the transport ended. Information, like the "transport closed" line the Orchestrator
                // writes right after it: once per disconnect, and wanted precisely on an installed Service.
                _logger.LogInformation("Pod {Serial} transport closed on read: {Error} ({Code})", _serial, error, (uint)error);
                return 0;
            }

            throw new IOException($"WinUSB read failed: {error}.", (int)error);
        }
    }

    public async ValueTask WriteFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
    {
        if (!TryStart(PodPipe.ControlOut, MemoryMarshal.AsMemory(frame), cancellationToken, out var transfer))
        {
            throw new IOException("The Pod transport is closed.");
        }

        var (error, bytes) = await transfer;
        cancellationToken.ThrowIfCancellationRequested();
        if (error != WIN32_ERROR.ERROR_SUCCESS)
        {
            throw new IOException($"WinUSB write failed: {error}.", (int)error);
        }

        if (bytes != frame.Length)
        {
            throw new IOException($"WinUSB wrote {bytes} of {frame.Length} bytes.");
        }
    }

    /// <summary>
    /// The PnP registration this transport answers query-remove through (docs/service/03-macro-architecture.md §3.2). Set once, right after construction,
    /// because the notification needs the transport and the transport needs the handle: the cycle is broken by
    /// attaching rather than by passing it in.
    /// </summary>
    internal void Attach(DeviceHandleNotification notification) => _notification = notification;

    /// <summary>
    /// Windows is asking whether we will let the device go, from a PnP callback that blocks the removal until it
    /// returns (docs/service/03-macro-architecture.md §3.2). Everything here is synchronous and bounded for that reason: cancel outstanding I/O, close both
    /// handles, return. There is deliberately no waiting for the drain — a transfer still completing will come back
    /// as <c>ERROR_OPERATION_ABORTED</c> or <c>ERROR_INVALID_HANDLE</c>, which <see cref="IsClosed"/> already reads as
    /// a closed transport, so the read loop ends and the session tears down on its own thread the way it would for
    /// any other disconnect. <see cref="DisposeAsync"/> then runs as usual and finds the handles already shut.
    ///
    /// The notification is *not* unregistered here: doing so from inside its own callback deadlocks.
    /// </summary>
    internal void CloseForQueryRemove()
    {
        lock (_submitGate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _pipes.CancelAll();
        }

        _pipes.Close();
    }

    public async ValueTask DisposeAsync()
    {
        lock (_submitGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (!_closed)
            {
                // Under the gate: no transfer can be submitted after this cancellation.
                _closed = true;
                _pipes.CancelAll();
            }
        }

        if (Volatile.Read(ref _inFlight) == 0)
        {
            _drained.TrySetResult();
        }

        var drained = await Task.WhenAny(_drained.Task, Task.Delay(_closeDrain())) == _drained.Task;

        // Idempotent, and already done when a query-remove got here first.
        _pipes.Close(); // closing the handle completes anything the driver did not cancel
        if (!drained)
        {
            drained = await Task.WhenAny(_drained.Task, Task.Delay(_closeDrain())) == _drained.Task;
        }

        // Safe here and nowhere else: this runs on a teardown thread, never inside the PnP callback, so waiting for
        // an in-flight callback to finish cannot deadlock against ourselves.
        _notification?.Dispose();
        _notification = null;

        // Freeing the bound handle with a completion still outstanding would crash its callback: leak it instead.
        if (drained)
        {
            _bound.Dispose();
            BoundReleased = true;
        }
    }

    private static bool IsClosed(WIN32_ERROR error) =>
        error is WIN32_ERROR.ERROR_OPERATION_ABORTED       // cancelled by DisposeAsync
            or WIN32_ERROR.ERROR_DEVICE_NOT_CONNECTED
            or WIN32_ERROR.ERROR_NO_SUCH_DEVICE
            or WIN32_ERROR.ERROR_BAD_COMMAND
            or WIN32_ERROR.ERROR_GEN_FAILURE
            or WIN32_ERROR.ERROR_FILE_NOT_FOUND
            or WIN32_ERROR.ERROR_INVALID_HANDLE;

    private unsafe bool TryStart(PodPipe pipe, Memory<byte> buffer, CancellationToken cancellationToken, out Task<(WIN32_ERROR Error, uint Bytes)> transfer)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Transfer op;
        lock (_submitGate)
        {
            if (_closed)
            {
                transfer = null!;
                return false;
            }

            Interlocked.Increment(ref _inFlight);
            op = new Transfer(this, buffer.Pin());
            op.Overlapped = _bound.AllocateNativeOverlapped(OnCompletion, op, null);
            op.WatchCancellation(cancellationToken); // before submitting, so a fast completion never races the registration

            // Success or pending: the completion is delivered through the completion port either way.
            var error = _pipes.Submit(pipe, (byte*)op.Pin.Pointer, (uint)buffer.Length, op.Overlapped);
            if (error is WIN32_ERROR.ERROR_SUCCESS or WIN32_ERROR.ERROR_IO_PENDING)
            {
                op.MarkSubmitted();
            }
            else
            {
                op.Finish(error, 0);
            }
        }

        transfer = op.Task;
        return true;
    }

    /// <summary>The completion-port callback; internal so tests can deliver a completion exactly as Windows does.</summary>
    internal static unsafe void Complete(uint errorCode, uint numBytes, NativeOverlapped* overlapped)
    {
        var op = (Transfer)ThreadPoolBoundHandle.GetNativeOverlappedState(overlapped)!;
        op.Finish((WIN32_ERROR)errorCode, numBytes);
    }

    private void OnTransferFinished()
    {
        if (Interlocked.Decrement(ref _inFlight) == 0 && Volatile.Read(ref _closed))
        {
            _drained.TrySetResult();
        }
    }

    /// <summary>One overlapped WinUSB call: its pinned buffer, its OVERLAPPED, and its completion.</summary>
    private sealed unsafe class Transfer(WinUsbPodTransport owner, MemoryHandle pin)
    {
        private readonly TaskCompletionSource<(WIN32_ERROR, uint)> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();
        private CancellationTokenRegistration _cancellation;
        private bool _submitted;
        private bool _cancelRequested;
        private bool _finished;

        public MemoryHandle Pin = pin;

        public NativeOverlapped* Overlapped;

        public Task<(WIN32_ERROR Error, uint Bytes)> Task => _completion.Task;

        public void WatchCancellation(CancellationToken cancellationToken)
        {
            if (cancellationToken.CanBeCanceled)
            {
                _cancellation = cancellationToken.UnsafeRegister(static state => ((Transfer)state!).Cancel(), this);
            }
        }

        public void MarkSubmitted()
        {
            lock (_gate)
            {
                _submitted = true;
                if (_cancelRequested && !_finished)
                {
                    CancelSubmitted();
                }
            }
        }

        public void Finish(WIN32_ERROR error, uint bytes)
        {
            lock (_gate)
            {
                if (_finished)
                {
                    return;
                }

                _finished = true;
            }

            _cancellation.Dispose();
            owner._bound.FreeNativeOverlapped(Overlapped);
            Pin.Dispose();
            _completion.TrySetResult((error, bytes));
            owner.OnTransferFinished();
        }

        private void Cancel()
        {
            // Under the gate, so a stale OVERLAPPED pointer (already freed and possibly reused) is never cancelled.
            lock (_gate)
            {
                _cancelRequested = true;
                if (_submitted && !_finished)
                {
                    CancelSubmitted();
                }
            }
        }

        /// <summary>
        /// Once the transport is closed there is nothing to cancel: closing cancelled everything outstanding, and the
        /// device handle may already be disposed, on which <c>CancelIoEx</c>'s <see cref="SafeHandle"/> overload throws
        /// <see cref="ObjectDisposedException"/> — from inside the token's callback, into whoever cancelled it (a
        /// session tearing down after a query-remove, docs/service/03-macro-architecture.md §3.2). The check skips the common case; the catch covers a close
        /// landing between the check and the call, which the transfer's gate does not exclude.
        /// </summary>
        private void CancelSubmitted()
        {
            if (Volatile.Read(ref owner._closed))
            {
                return;
            }

            try
            {
                owner._pipes.Cancel(Overlapped);
            }
            catch (ObjectDisposedException)
            {
                // Closed after the check: the close already completes this transfer.
            }
        }
    }
}
