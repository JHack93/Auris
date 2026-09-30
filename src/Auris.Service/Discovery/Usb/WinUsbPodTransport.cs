using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Auris.Service.Pods;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Devices.Usb;
using Windows.Win32.Foundation;

namespace Auris.Service.Discovery.Usb;

/// <summary>
/// Control channel over the Pod's Interrupt IN/OUT endpoints (root CLAUDE.md §5.3). Truly asynchronous: the device handle
/// is opened overlapped and bound to the thread pool's completion port, so no thread is ever blocked on USB I/O (§4.2).
/// Designed for one concurrent reader and one concurrent writer, which is how PodLink uses it.
/// </summary>
[SupportedOSPlatform("windows8.0")] // holds a DeviceHandleNotification (§3.2); only ever constructed by WinUsbPodDeviceOpener
internal sealed class WinUsbPodTransport : IPodTransport
{
    private static readonly unsafe IOCompletionCallback OnCompletion = Complete;

    private readonly SafeFileHandle _file;
    private readonly WinUsb_FreeSafeHandle _usb;
    private readonly ThreadPoolBoundHandle _bound;
    private readonly UsbPipeInfo _in;
    private readonly UsbPipeInfo _out;

    /// <summary>Bound on each of the two close-drain waits below; read each time the transport closes.</summary>
    private readonly Func<TimeSpan> _closeDrain;

    public static readonly TimeSpan DefaultCloseDrain = TimeSpan.FromSeconds(2);
    private readonly Lock _submitGate = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _inFlight;

    /// <summary>
    /// No further transfers may be submitted and the handles are closed (or about to be). Deliberately distinct from
    /// <see cref="_disposed"/>: a query-remove (§3.2) closes the handles from a PnP callback that cannot wait for the
    /// drain, and the ordinary teardown still has to run afterwards to unregister and free what is left.
    /// </summary>
    private bool _closed;

    private bool _disposed;
    private DeviceHandleNotification? _notification;

    private readonly ILogger _logger;
    private readonly string _serial;

    public WinUsbPodTransport(SafeFileHandle file, WinUsb_FreeSafeHandle usb, UsbPipeInfo interruptIn, UsbPipeInfo interruptOut, TimeSpan handshakeTimeout, ILogger logger, string serial, Func<TimeSpan>? closeDrain = null)
    {
        _logger = logger;
        _serial = serial;
        _closeDrain = closeDrain ?? (() => DefaultCloseDrain);
        _file = file;
        _usb = usb;
        _in = interruptIn;
        _out = interruptOut;
        HandshakeTimeout = handshakeTimeout;
        _bound = ThreadPoolBoundHandle.BindHandle(file);
    }

    public TimeSpan HandshakeTimeout { get; }

    public async ValueTask<int> ReadFrameAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        // Never ask for more than one packet: a full-size packet would otherwise not end the transfer.
        var packet = buffer[..Math.Min(buffer.Length, _in.MaxPacketSize)];
        while (true)
        {
            if (!TryStart(read: true, packet, cancellationToken, out var transfer))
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
                // §22.2, finding 4: which of the codes read as "closed" it was is otherwise lost here — the session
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
        if (!TryStart(read: false, MemoryMarshal.AsMemory(frame), cancellationToken, out var transfer))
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
    /// The PnP registration this transport answers query-remove through (§3.2). Set once, right after construction,
    /// because the notification needs the transport and the transport needs the handle: the cycle is broken by
    /// attaching rather than by passing it in.
    /// </summary>
    internal void Attach(DeviceHandleNotification notification) => _notification = notification;

    /// <summary>
    /// Windows is asking whether we will let the device go, from a PnP callback that blocks the removal until it
    /// returns (§3.2). Everything here is synchronous and bounded for that reason: cancel outstanding I/O, close both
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
            CancelAll();
        }

        _usb.Dispose();
        _file.Dispose();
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
                CancelAll();
            }
        }

        if (Volatile.Read(ref _inFlight) == 0)
        {
            _drained.TrySetResult();
        }

        var drained = await Task.WhenAny(_drained.Task, Task.Delay(_closeDrain())) == _drained.Task;

        // Idempotent, and already done when a query-remove got here first.
        _usb.Dispose();
        _file.Dispose(); // closing the handle completes anything the driver did not cancel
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
        }
    }

    private unsafe void CancelAll() => PInvoke.CancelIoEx(_file, null);

    private static bool IsClosed(WIN32_ERROR error) =>
        error is WIN32_ERROR.ERROR_OPERATION_ABORTED       // cancelled by DisposeAsync
            or WIN32_ERROR.ERROR_DEVICE_NOT_CONNECTED
            or WIN32_ERROR.ERROR_NO_SUCH_DEVICE
            or WIN32_ERROR.ERROR_BAD_COMMAND
            or WIN32_ERROR.ERROR_GEN_FAILURE
            or WIN32_ERROR.ERROR_FILE_NOT_FOUND
            or WIN32_ERROR.ERROR_INVALID_HANDLE;

    private unsafe bool TryStart(bool read, Memory<byte> buffer, CancellationToken cancellationToken, out Task<(WIN32_ERROR Error, uint Bytes)> transfer)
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

            var addedRef = false;
            _usb.DangerousAddRef(ref addedRef);
            try
            {
                var handle = (WINUSB_INTERFACE_HANDLE)_usb.DangerousGetHandle();
                var data = (byte*)op.Pin.Pointer;
                BOOL started = read
                    ? PInvoke.WinUsb_ReadPipe(handle, _in.EndpointAddress, data, (uint)buffer.Length, null, op.Overlapped)
                    : PInvoke.WinUsb_WritePipe(handle, _out.EndpointAddress, data, (uint)buffer.Length, null, op.Overlapped);

                // Success or pending: the completion is delivered through the completion port either way.
                var error = started ? WIN32_ERROR.ERROR_SUCCESS : (WIN32_ERROR)Marshal.GetLastPInvokeError();
                if (error is WIN32_ERROR.ERROR_SUCCESS or WIN32_ERROR.ERROR_IO_PENDING)
                {
                    op.MarkSubmitted();
                }
                else
                {
                    op.Finish(error, 0);
                }
            }
            finally
            {
                if (addedRef)
                {
                    _usb.DangerousRelease();
                }
            }
        }

        transfer = op.Task;
        return true;
    }

    private static unsafe void Complete(uint errorCode, uint numBytes, NativeOverlapped* overlapped)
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
                    PInvoke.CancelIoEx(owner._file, Overlapped);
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
                    PInvoke.CancelIoEx(owner._file, Overlapped);
                }
            }
        }
    }
}
