using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Auris.Contracts.Protocol;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Devices.Usb;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace Auris.PodTestBench.Transport;

/// <summary>
/// A real Auris Pod over WinUSB: every pipe of its single interface on one handle (docs/pod/02-usb-transport.md §2.1,
/// §2.3), with overlapped I/O bound to the thread pool, so no thread waits on USB and a pending read can be cancelled
/// on its own — which is how the bench stops reading.
/// </summary>
/// <remarks>
/// Written for the bench, not shared with Auris Service's <c>WinUsbPodTransport</c>: the bench exists to check
/// Service's assumptions, which it cannot do through Service's code. The traps it avoids are the ones recorded in
/// docs/service/22-first-real-pod-run.md §22 (the overlapped device handle, a null LengthTransferred on a synchronous
/// call, picking the Control pipes by type rather than by position).
/// </remarks>
internal sealed class WinUsbTransport : IBenchTransport
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private static readonly TimeSpan CloseDrain = TimeSpan.FromSeconds(2);
    private static readonly unsafe IOCompletionCallback OnCompletion = Complete;

    private readonly SafeFileHandle _file;
    private readonly WinUsb_FreeSafeHandle _usb;
    private readonly ThreadPoolBoundHandle _bound;
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _closing;
    private bool _disposed;
    private int _inFlight;
    private IDisposable? _notification; // a HandleNotification, registered only on Windows 8 and later

    private WinUsbTransport(string path, SafeFileHandle file, WinUsb_FreeSafeHandle usb, PodIdentity identity, IReadOnlyList<PipeInfo> pipes, byte controlIn, byte controlOut)
    {
        Path = path;
        _file = file;
        _usb = usb;
        Identity = identity;
        Pipes = pipes;
        ControlIn = controlIn;
        ControlOut = controlOut;
        Capabilities = TransportCapabilities.ControlTransfers | TransportCapabilities.PipeReset | TransportCapabilities.ReadStallsDevice
            | (pipes.Any(p => p.Type == PipeType.Bulk) ? TransportCapabilities.DataChannel : TransportCapabilities.None);
        _bound = ThreadPoolBoundHandle.BindHandle(file);
        if (OperatingSystem.IsWindowsVersionAtLeast(8))
        {
            _notification = HandleNotification.TryRegister(file, ReleaseForWindows);
        }
    }

    private unsafe delegate BOOL NativeCall(WINUSB_INTERFACE_HANDLE handle, byte* data, uint length, NativeOverlapped* overlapped);

    public string Kind => "winusb";

    public string Path { get; }

    public PodIdentity Identity { get; }

    public IReadOnlyList<PipeInfo> Pipes { get; }

    public byte ControlIn { get; }

    public byte ControlOut { get; }

    public TransportCapabilities Capabilities { get; }

    public Task Closed => _closed.Task;

    public string? ClosedReason { get; private set; }

    /// <summary>Opens the Pod at a device interface path. Every failure is a <see cref="BenchException"/> saying what was found.</summary>
    public static WinUsbTransport Open(string path)
    {
        var file = PInvoke.CreateFile(
            path,
            GenericRead | GenericWrite,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            // FILE_FLAG_OVERLAPPED is mandatory: WinUsb_Initialize rejects a synchronous handle with ERROR_INVALID_HANDLE.
            FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OVERLAPPED,
            null);
        if (file.IsInvalid)
        {
            var error = (WIN32_ERROR)Marshal.GetLastPInvokeError();
            file.Dispose();
            throw error switch
            {
                // WinUSB gives a device to one process at a time.
                WIN32_ERROR.ERROR_ACCESS_DENIED or WIN32_ERROR.ERROR_SHARING_VIOLATION =>
                    new PodHeldException($"the Pod is held by another process ({error}); WinUSB opens a device for one process at a time — stop Auris Service or the other bench first"),
                WIN32_ERROR.ERROR_FILE_NOT_FOUND or WIN32_ERROR.ERROR_PATH_NOT_FOUND or WIN32_ERROR.ERROR_DEVICE_NOT_CONNECTED or WIN32_ERROR.ERROR_NO_SUCH_DEVICE =>
                    new BenchException($"the Pod is no longer present at '{path}' ({error})"),
                _ => new BenchException($"the Pod could not be opened: {error} ({new Win32Exception((int)error).Message})"),
            };
        }

        WinUsb_FreeSafeHandle? usb = null;
        try
        {
            if (!PInvoke.WinUsb_Initialize(file, out usb))
            {
                throw new BenchException($"WinUSB refused the Pod: {new Win32Exception().Message}");
            }

            var identity = ReadIdentity(usb);
            if (!PInvoke.WinUsb_QueryInterfaceSettings(usb, 0, out var settings))
            {
                throw new BenchException($"the Pod's interface could not be read: {new Win32Exception().Message}");
            }

            var pipes = new List<PipeInfo>(settings.bNumEndpoints);
            for (byte i = 0; i < settings.bNumEndpoints; i++)
            {
                if (!PInvoke.WinUsb_QueryPipe(usb, 0, i, out var pipe))
                {
                    throw new BenchException($"pipe {i} could not be read: {new Win32Exception().Message}");
                }

                pipes.Add(new PipeInfo(pipe.PipeId, (PipeType)pipe.PipeType, pipe.MaximumPacketSize, pipe.Interval));
            }

            // By endpoint TYPE, never by position: "the last IN and OUT seen" silently picks the Bulk pair.
            var controlIn = pipes.FirstOrDefault(p => p.Type == PipeType.Interrupt && p.IsIn).Address;
            var controlOut = pipes.FirstOrDefault(p => p.Type == PipeType.Interrupt && !p.IsIn).Address;
            if (controlIn == 0 || controlOut == 0)
            {
                var found = pipes.Count == 0 ? "none" : string.Join(", ", pipes);
                throw new BenchException($"no Interrupt IN/OUT pair on the Pod's interface (found: {found}); expected the Control channel at 0x01/0x81");
            }

            return new WinUsbTransport(path, file, usb, identity, pipes, controlIn, controlOut);
        }
        catch
        {
            usb?.Dispose();
            file.Dispose();
            throw;
        }
    }

    public async ValueTask<int> ReadAsync(byte pipe, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        while (true)
        {
            var (error, bytes) = await Submit(buffer, ReadCall(pipe), cancellationToken);
            if (error == WIN32_ERROR.ERROR_SUCCESS)
            {
                if (bytes == 0)
                {
                    continue; // a zero-length packet carries no frame
                }

                return (int)bytes;
            }

            ThrowIfAborted(error, cancellationToken);
            if (IsGone(error))
            {
                MarkClosed();
                return 0;
            }

            throw new IOException($"WinUSB read on pipe 0x{pipe:X2} failed: {error}.", (int)error);
        }
    }

    public async ValueTask WriteAsync(byte pipe, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        var (error, bytes) = await Submit(MemoryMarshal.AsMemory(data), WriteCall(pipe), cancellationToken);
        ThrowIfAborted(error, cancellationToken);
        if (IsGone(error))
        {
            MarkClosed();
            throw new TransportClosedException($"the Pod went away during a write on pipe 0x{pipe:X2} ({error})");
        }

        if (error != WIN32_ERROR.ERROR_SUCCESS)
        {
            throw new IOException($"WinUSB write on pipe 0x{pipe:X2} failed: {error}.", (int)error);
        }

        if (bytes != data.Length)
        {
            throw new IOException($"short write on pipe 0x{pipe:X2}: {bytes} of {data.Length} bytes.");
        }
    }

    public async ValueTask<int> ControlTransferAsync(UsbSetupPacket setup, Memory<byte> data, CancellationToken cancellationToken)
    {
        var packet = new WINUSB_SETUP_PACKET
        {
            RequestType = setup.RequestType,
            Request = setup.Request,
            Value = setup.Value,
            Index = setup.Index,
            Length = setup.Length,
        };
        var (error, bytes) = await Submit(data[..Math.Min(data.Length, setup.Length)], ControlCall(packet), cancellationToken);
        ThrowIfAborted(error, cancellationToken);
        if (IsGone(error))
        {
            MarkClosed();
            throw new TransportClosedException($"the Pod went away during a control transfer ({error})");
        }

        if (error != WIN32_ERROR.ERROR_SUCCESS)
        {
            // The device stalled the request, or WinUSB refused it.
            throw new IOException($"control transfer {setup} failed: {error}.", (int)error);
        }

        return (int)bytes;
    }

    // Synchronous on purpose: one short IOCTL each, made on request, never on a hot path.
    public ValueTask ResetPipeAsync(byte pipe) => PipeCall(pipe, "reset", h => PInvoke.WinUsb_ResetPipe(h, pipe));

    public ValueTask AbortPipeAsync(byte pipe) => PipeCall(pipe, "abort", h => PInvoke.WinUsb_AbortPipe(h, pipe));

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (!_closing)
            {
                _closing = true;
                ClosedReason ??= "closed by the bench";
                CancelAll();
            }

            if (_inFlight == 0)
            {
                _drained.TrySetResult();
            }
        }

        // Here, on the teardown thread, never inside the notification's own callback.
        _notification?.Dispose();
        _notification = null;

        var drained = await Task.WhenAny(_drained.Task, Task.Delay(CloseDrain)) == _drained.Task;
        _usb.Dispose();
        _file.Dispose(); // completes anything the driver did not cancel
        if (!drained)
        {
            drained = await Task.WhenAny(_drained.Task, Task.Delay(CloseDrain)) == _drained.Task;
        }

        // Freeing the bound handle under an outstanding completion would crash its callback: leak it instead.
        if (drained)
        {
            _bound.Dispose();
        }

        _closed.TrySetResult();
    }

    private unsafe void CancelAll() => PInvoke.CancelIoEx(_file, null);

    private ValueTask PipeCall(byte pipe, string what, Func<WINUSB_INTERFACE_HANDLE, BOOL> call)
    {
        lock (_gate)
        {
            if (_closing)
            {
                throw new TransportClosedException("the transport is closed");
            }

            var addedRef = false;
            _usb.DangerousAddRef(ref addedRef);
            try
            {
                if (!call((WINUSB_INTERFACE_HANDLE)_usb.DangerousGetHandle()))
                {
                    throw new IOException($"pipe 0x{pipe:X2} {what} failed: {new Win32Exception().Message}");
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

        return ValueTask.CompletedTask;
    }

    private static unsafe NativeCall ReadCall(byte pipe) => (h, data, length, overlapped) => PInvoke.WinUsb_ReadPipe(h, pipe, data, length, null, overlapped);

    private static unsafe NativeCall WriteCall(byte pipe) => (h, data, length, overlapped) => PInvoke.WinUsb_WritePipe(h, pipe, data, length, null, overlapped);

    private static unsafe NativeCall ControlCall(WINUSB_SETUP_PACKET packet) => (h, data, length, overlapped) => PInvoke.WinUsb_ControlTransfer(h, packet, data, length, null, overlapped);

    private unsafe Task<(WIN32_ERROR Error, uint Bytes)> Submit(Memory<byte> buffer, NativeCall call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_closing)
            {
                return Task.FromResult((WIN32_ERROR.ERROR_DEVICE_NOT_CONNECTED, 0u));
            }

            _inFlight++;
            var op = new Operation(this, buffer.Pin());
            op.Overlapped = _bound.AllocateNativeOverlapped(OnCompletion, op, null);
            op.WatchCancellation(cancellationToken); // before submitting, so a fast completion never races the registration

            WIN32_ERROR error;
            var addedRef = false;
            _usb.DangerousAddRef(ref addedRef);
            try
            {
                error = call((WINUSB_INTERFACE_HANDLE)_usb.DangerousGetHandle(), (byte*)op.Pin.Pointer, (uint)buffer.Length, op.Overlapped)
                    ? WIN32_ERROR.ERROR_SUCCESS
                    : (WIN32_ERROR)Marshal.GetLastPInvokeError();
            }
            finally
            {
                if (addedRef)
                {
                    _usb.DangerousRelease();
                }
            }

            // Success or pending: the completion arrives through the completion port either way.
            if (error is WIN32_ERROR.ERROR_SUCCESS or WIN32_ERROR.ERROR_IO_PENDING)
            {
                op.MarkSubmitted();
            }
            else
            {
                op.Finish(error, 0);
            }

            return op.Task;
        }
    }

    private void ThrowIfAborted(WIN32_ERROR error, CancellationToken cancellationToken)
    {
        // Aborted while the transport stays open: the caller cancelled, or someone aborted the pipe. Either way the
        // transfer did not happen and the transport is still usable.
        if (error == WIN32_ERROR.ERROR_OPERATION_ABORTED && !Volatile.Read(ref _closing))
        {
            throw new OperationCanceledException("the transfer was cancelled", cancellationToken);
        }
    }

    private static bool IsGone(WIN32_ERROR error) =>
        error is WIN32_ERROR.ERROR_OPERATION_ABORTED // only reached while closing
            or WIN32_ERROR.ERROR_DEVICE_NOT_CONNECTED
            or WIN32_ERROR.ERROR_NO_SUCH_DEVICE
            or WIN32_ERROR.ERROR_BAD_COMMAND
            or WIN32_ERROR.ERROR_GEN_FAILURE
            or WIN32_ERROR.ERROR_FILE_NOT_FOUND
            or WIN32_ERROR.ERROR_INVALID_HANDLE;

    private void MarkClosed()
    {
        lock (_gate)
        {
            ClosedReason ??= "the Pod went away";
        }

        _closed.TrySetResult();
    }

    /// <summary>The answer to Windows' query-remove: stop everything and close the handle now, inside the PnP callback.</summary>
    private void ReleaseForWindows(string why)
    {
        lock (_gate)
        {
            if (_closing)
            {
                return;
            }

            _closing = true;
            ClosedReason = why;
            CancelAll();
            if (_inFlight == 0)
            {
                _drained.TrySetResult();
            }
        }

        _usb.Dispose();
        _file.Dispose();
        _closed.TrySetResult();
    }

    private void OnFinished()
    {
        lock (_gate)
        {
            if (--_inFlight == 0 && _closing)
            {
                _drained.TrySetResult();
            }
        }
    }

    private static unsafe void Complete(uint errorCode, uint numBytes, NativeOverlapped* overlapped)
    {
        var op = (Operation)ThreadPoolBoundHandle.GetNativeOverlappedState(overlapped)!;
        op.Finish((WIN32_ERROR)errorCode, numBytes);
    }

    private static unsafe PodIdentity ReadIdentity(WinUsb_FreeSafeHandle usb)
    {
        Span<byte> buffer = stackalloc byte[255];
        const byte deviceDescriptorType = 1;
        const byte stringDescriptorType = 3;

        if (!PInvoke.WinUsb_GetDescriptor(usb, deviceDescriptorType, 0, 0, buffer, out var length) || length < 18)
        {
            throw new BenchException("the Pod's USB device descriptor is unreadable");
        }

        var vendorId = BitConverter.ToUInt16(buffer[8..10]);
        var productId = BitConverter.ToUInt16(buffer[10..12]);
        var serialIndex = buffer[16];

        var serial = "";
        if (serialIndex != 0)
        {
            ushort languageId = 0x0409;
            if (PInvoke.WinUsb_GetDescriptor(usb, stringDescriptorType, 0, 0, buffer, out var langLength) && langLength >= 4)
            {
                languageId = BitConverter.ToUInt16(buffer[2..4]);
            }

            if (PInvoke.WinUsb_GetDescriptor(usb, stringDescriptorType, serialIndex, languageId, buffer, out var strLength) && strLength >= 2)
            {
                serial = System.Text.Encoding.Unicode.GetString(buffer[2..(int)strLength]);
            }
        }

        return new PodIdentity(vendorId, productId, serial);
    }

    /// <summary>One overlapped WinUSB call: its pinned buffer, its OVERLAPPED and its completion.</summary>
    private sealed unsafe class Operation(WinUsbTransport owner, MemoryHandle pin)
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
                _cancellation = cancellationToken.UnsafeRegister(static state => ((Operation)state!).Cancel(), this);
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
            owner.OnFinished();
        }

        private void Cancel()
        {
            // Under the gate, so a freed (and possibly reused) OVERLAPPED is never cancelled.
            lock (_gate)
            {
                _cancelRequested = true;
                if (_submitted && !_finished)
                {
                    CancelSubmitted();
                }
            }
        }

        private void CancelSubmitted()
        {
            if (Volatile.Read(ref owner._closing))
            {
                return; // closing cancelled everything already
            }

            try
            {
                PInvoke.CancelIoEx(owner._file, Overlapped);
            }
            catch (ObjectDisposedException)
            {
                // Closed after the check: the close completes this transfer.
            }
        }
    }
}

/// <summary>Another process has the Pod open; WinUSB gives a device to one process at a time.</summary>
public sealed class PodHeldException(string message) : BenchException(message);
