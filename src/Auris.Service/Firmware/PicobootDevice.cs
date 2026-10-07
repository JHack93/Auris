using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.Devices.Properties;
using Windows.Win32.Devices.Usb;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace Auris.Service.Firmware;

/// <summary>
/// The boot ROM's PICOBOOT interface over WinUSB (docs/service/23-pod-firmware-update.md §23.2), ported from the spike's loader
/// client (branch <c>spike/pod-firmware-update</c>, <c>tools/debug/fw-update-bootsel/PicobootClient</c>) onto
/// overlapped I/O: the handle is bound to the thread pool, so a transfer holds no thread while it runs (docs/service/04-concurrency.md §4.2). The
/// protocol (pico-sdk <c>boot/picoboot.h</c>): a 32-byte command on the bulk OUT pipe, its data in its direction, then a
/// zero-length ack the other way. Commands are strictly one at a time; an error stalls the endpoint, and the
/// <c>IF_RESET</c> vendor request clears it.
/// </summary>
[SupportedOSPlatform("windows8.0")]
internal sealed class PicobootDevice : IPicoboot
{
    private const uint Magic = 0x431fd10b;
    private const byte IfReset = 0x41;
    private const byte CmdExclusiveAccess = 0x01, CmdFlashErase = 0x03, CmdRead = 0x84, CmdWrite = 0x05,
        CmdExitXip = 0x06, CmdReboot2 = 0x0a, CmdGetInfo = 0x8b;

    private const byte GetInfoSys = 1;
    private const uint SysInfoChipInfo = 0x0001, SysInfoFlashDevInfo = 0x0008, SysInfoBootInfo = 0x0040;

    /// <summary>A bulk transfer that has not completed in this long has failed (WinUSB's own pipe timeout).</summary>
    private const uint PipeTimeoutMs = 10_000;

    private static readonly unsafe IOCompletionCallback OnCompletion = Complete;

    private readonly SafeFileHandle _file;
    private readonly WinUsb_FreeSafeHandle _usb;
    private readonly ThreadPoolBoundHandle _bound;
    private readonly byte _interface;
    private readonly byte _out;
    private readonly byte _in;
    private uint _token = 1;

    private PicobootDevice(SafeFileHandle file, WinUsb_FreeSafeHandle usb, byte iface, byte outPipe, byte inPipe)
    {
        (_file, _usb, _interface, _out, _in) = (file, usb, iface, outPipe, inPipe);
        _bound = ThreadPoolBoundHandle.BindHandle(file);
    }

    /// <summary>Opens the PICOBOOT interface at <paramref name="devicePath"/> and clears any stall left from before.</summary>
    public static async Task<PicobootDevice> OpenAsync(string devicePath, CancellationToken cancellationToken)
    {
        var file = PInvoke.CreateFile(
            devicePath,
            0x80000000 | 0x40000000, // GENERIC_READ | GENERIC_WRITE
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OVERLAPPED,
            null);
        if (file.IsInvalid)
        {
            var error = new Win32Exception();
            file.Dispose();
            throw new IOException($"The Pod's loader could not be opened: {error.Message}", error);
        }

        WinUsb_FreeSafeHandle? usb = null;
        try
        {
            if (!PInvoke.WinUsb_Initialize(file, out usb))
            {
                throw new IOException($"WinUSB refused the Pod's loader: {new Win32Exception().Message}");
            }

            if (!PInvoke.WinUsb_QueryInterfaceSettings(usb, 0, out var settings))
            {
                throw new IOException($"The loader's interface could not be read: {new Win32Exception().Message}");
            }

            byte outPipe = 0, inPipe = 0;
            for (byte i = 0; i < settings.bNumEndpoints; i++)
            {
                if (!PInvoke.WinUsb_QueryPipe(usb, 0, i, out var pipe))
                {
                    throw new IOException($"The loader's endpoints could not be read: {new Win32Exception().Message}");
                }

                if (pipe.PipeType == USBD_PIPE_TYPE.UsbdPipeTypeBulk)
                {
                    if ((pipe.PipeId & 0x80) != 0)
                    {
                        inPipe = pipe.PipeId;
                    }
                    else
                    {
                        outPipe = pipe.PipeId;
                    }
                }
            }

            if (outPipe == 0 || inPipe == 0)
            {
                throw new IOException("The loader's PICOBOOT interface has no bulk endpoint pair.");
            }

            foreach (var pipe in new[] { outPipe, inPipe })
            {
                SetPipeTimeout(usb, pipe);
            }

            var device = new PicobootDevice(file, usb, settings.bInterfaceNumber, outPipe, inPipe);
            try
            {
                device.ResetInterface();
            }
            catch
            {
                await device.DisposeAsync();
                throw;
            }

            return device;
        }
        catch
        {
            if (usb is not null && !usb.IsClosed)
            {
                usb.Dispose();
            }

            file.Dispose();
            throw;
        }
    }

    private static unsafe void SetPipeTimeout(WinUsb_FreeSafeHandle usb, byte pipe)
    {
        var timeout = PipeTimeoutMs;
        if (!PInvoke.WinUsb_SetPipePolicy((WINUSB_INTERFACE_HANDLE)usb.DangerousGetHandle(), pipe, WINUSB_PIPE_POLICY.PIPE_TRANSFER_TIMEOUT, sizeof(uint), &timeout))
        {
            throw new IOException($"The loader's pipe timeout could not be set: {new Win32Exception().Message}");
        }
    }

    public Task ExclusiveAccessAsync(CancellationToken cancellationToken) =>
        CommandAsync(CmdExclusiveAccess, [1], 0, null, cancellationToken); // EXCLUSIVE: the drive (if any) goes read-only

    public Task ExitXipAsync(CancellationToken cancellationToken) => CommandAsync(CmdExitXip, [], 0, null, cancellationToken);

    public Task EraseAsync(uint address, uint size, CancellationToken cancellationToken) =>
        CommandAsync(CmdFlashErase, Range(address, size), 0, null, cancellationToken);

    public Task WriteAsync(uint address, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
        CommandAsync(CmdWrite, Range(address, (uint)data.Length), (uint)data.Length, MemoryMarshal.AsMemory(data), cancellationToken);

    public async Task<byte[]> ReadAsync(uint address, uint size, CancellationToken cancellationToken)
    {
        var data = new byte[size];
        await CommandAsync(CmdRead, Range(address, size), size, data, cancellationToken);
        return data;
    }

    /// <summary>
    /// <c>GET_INFO</c> with <c>SYS_INFO_BOOT_INFO</c>: the same words the ROM's <c>get_sys_info</c> returns — the flags
    /// answered, then boot_info_t, whose third byte is the partition booted last (pico/bootrom.h).
    /// </summary>
    public async Task<LoaderBootInfo> GetBootInfoAsync(CancellationToken cancellationToken)
    {
        var args = new byte[16];
        args[0] = GetInfoSys;
        BinaryPrimitives.WriteUInt32LittleEndian(args.AsSpan(4), SysInfoBootInfo);
        var reply = new byte[32];
        await CommandAsync(CmdGetInfo, args, (uint)reply.Length, reply, cancellationToken, exactLength: false);
        return ParseBootInfo(reply);
    }

    /// <summary>Exposed for tests: the reply is a word count, the flags answered, then boot_info_t.</summary>
    internal static LoaderBootInfo ParseBootInfo(ReadOnlySpan<byte> reply)
    {
        var words = BinaryPrimitives.ReadUInt32LittleEndian(reply);
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(reply[4..]);
        if (words < 2 || (flags & SysInfoBootInfo) == 0)
        {
            return new LoaderBootInfo(-1);
        }

        var partition = (sbyte)reply[8 + 2]; // diagnostic partition, boot type, then the partition booted
        return new LoaderBootInfo(partition >= 0 ? partition : -1);
    }

    /// <summary>
    /// <c>GET_INFO</c> with CHIP_INFO and FLASH_DEV_INFO in one call: the words come in flag order — package, device ID,
    /// wafer ID, then the flash device info (pico/bootrom.h).
    /// </summary>
    public async Task<LoaderChipInfo> GetChipInfoAsync(CancellationToken cancellationToken)
    {
        var args = new byte[16];
        args[0] = GetInfoSys;
        BinaryPrimitives.WriteUInt32LittleEndian(args.AsSpan(4), SysInfoChipInfo | SysInfoFlashDevInfo);
        var reply = new byte[32];
        await CommandAsync(CmdGetInfo, args, (uint)reply.Length, reply, cancellationToken, exactLength: false);
        return ParseChipInfo(reply);
    }

    /// <summary>
    /// Exposed for tests. The count covers the flags word and the four after it. The chip ID is wafer ID then device ID, high word first, as picotool prints it. The flash size
    /// is 4 KB shifted by the CS0 size field (bits 8–11), which is 0 when no flash was detected.
    /// </summary>
    internal static LoaderChipInfo ParseChipInfo(ReadOnlySpan<byte> reply)
    {
        var words = BinaryPrimitives.ReadUInt32LittleEndian(reply);
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(reply[4..]);
        if (words < 5 || (flags & (SysInfoChipInfo | SysInfoFlashDevInfo)) != (SysInfoChipInfo | SysInfoFlashDevInfo))
        {
            throw new IOException($"The loader did not report chip and flash info (flags 0x{flags:x}).");
        }

        var deviceId = BinaryPrimitives.ReadUInt32LittleEndian(reply[12..]);
        var waferId = BinaryPrimitives.ReadUInt32LittleEndian(reply[16..]);
        var flashDevInfo = BinaryPrimitives.ReadUInt32LittleEndian(reply[20..]);
        var sizeField = (int)((flashDevInfo >> 8) & 0xf);
        return new LoaderChipInfo(((ulong)waferId << 32) | deviceId, sizeField == 0 ? null : 4096L << sizeField);
    }

    public Task RebootAsync(uint flags, uint delayMs, uint param0, uint param1, CancellationToken cancellationToken)
    {
        var args = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(args, flags);
        BinaryPrimitives.WriteUInt32LittleEndian(args.AsSpan(4), delayMs);
        BinaryPrimitives.WriteUInt32LittleEndian(args.AsSpan(8), param0);
        BinaryPrimitives.WriteUInt32LittleEndian(args.AsSpan(12), param1);
        return CommandAsync(CmdReboot2, args, 0, null, cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        // Nothing is in flight here: every command is awaited to completion before the next one starts.
        _bound.Dispose();
        _usb.Dispose();
        _file.Dispose();
        return ValueTask.CompletedTask;
    }

    private static byte[] Range(uint address, uint size)
    {
        var args = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(args, address);
        BinaryPrimitives.WriteUInt32LittleEndian(args.AsSpan(4), size);
        return args;
    }

    /// <param name="exactLength">
    /// False only for <c>GET_INFO</c>, whose reply may be shorter than the buffer asked for; every other transfer must
    /// move exactly its length.
    /// </param>
    private async Task CommandAsync(byte id, byte[] args, uint transferLength, Memory<byte>? data, CancellationToken cancellationToken, bool exactLength = true)
    {
        var command = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(command, Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(command.AsSpan(4), _token++);
        command[8] = id;
        command[9] = (byte)args.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(command.AsSpan(12), transferLength);
        args.CopyTo(command, 16);

        var isIn = (id & 0x80) != 0;
        try
        {
            await ExactlyAsync(_out, command, cancellationToken);
            if (transferLength > 0)
            {
                if (exactLength)
                {
                    await ExactlyAsync(isIn ? _in : _out, data!.Value, cancellationToken);
                }
                else
                {
                    await TransferAsync(isIn ? _in : _out, data!.Value, cancellationToken);
                }
            }

            // The ack runs opposite to the data: a zero-length packet read after an OUT command, sent after an IN one.
            if (isIn)
            {
                await TransferAsync(_out, Memory<byte>.Empty, cancellationToken);
            }
            else
            {
                var ack = new byte[64];
                var got = await TransferAsync(_in, ack, cancellationToken);
                if (got != 0)
                {
                    throw new IOException($"Loader command 0x{id:X2}: expected a zero-length ack, got {got} bytes.");
                }
            }
        }
        catch (IOException)
        {
            // An error stalls the endpoint; clear it so the next command (or a retry) starts clean.
            TryResetInterface();
            throw;
        }
    }

    private async Task ExactlyAsync(byte pipe, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var moved = await TransferAsync(pipe, buffer, cancellationToken);
        if (moved != buffer.Length)
        {
            throw new IOException($"Short USB transfer on pipe 0x{pipe:X2}: {moved} of {buffer.Length} bytes.");
        }
    }

    /// <summary>One overlapped bulk transfer, completed through the thread pool's completion port.</summary>
    private async Task<uint> TransferAsync(byte pipe, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var op = Submit(pipe, buffer);

        using (cancellationToken.UnsafeRegister(static state =>
        {
            var (device, transfer) = ((PicobootDevice, Transfer))state!;
            transfer.Cancel(device._file);
        }, (this, op)))
        {
            var (result, bytes) = await op.Task;
            if (result == WIN32_ERROR.ERROR_SUCCESS)
            {
                return bytes;
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new IOException($"USB transfer on the Pod's loader failed: {result}.", (int)result);
        }
    }

    private unsafe Transfer Submit(byte pipe, Memory<byte> buffer)
    {
        var op = new Transfer(buffer.Pin()) { Bound = _bound };
        op.Overlapped = _bound.AllocateNativeOverlapped(OnCompletion, op, null);

        var addedRef = false;
        _usb.DangerousAddRef(ref addedRef);
        try
        {
            var handle = (WINUSB_INTERFACE_HANDLE)_usb.DangerousGetHandle();
            var data = (byte*)op.Pin.Pointer;
            BOOL started = (pipe & 0x80) != 0
                ? PInvoke.WinUsb_ReadPipe(handle, pipe, data, (uint)buffer.Length, null, op.Overlapped)
                : PInvoke.WinUsb_WritePipe(handle, pipe, data, (uint)buffer.Length, null, op.Overlapped);
            var error = started ? WIN32_ERROR.ERROR_SUCCESS : (WIN32_ERROR)Marshal.GetLastPInvokeError();
            if (error is not (WIN32_ERROR.ERROR_SUCCESS or WIN32_ERROR.ERROR_IO_PENDING))
            {
                op.Finish(_bound, error, 0); // never submitted: no completion will come
            }
        }
        finally
        {
            if (addedRef)
            {
                _usb.DangerousRelease();
            }
        }

        return op;
    }

    private unsafe void ResetInterface()
    {
        // Synchronous on purpose: a single short control request, made only when opening and after a failure.
        var setup = new WINUSB_SETUP_PACKET { RequestType = 0x41, Request = IfReset, Value = 0, Index = _interface, Length = 0 };
        if (!PInvoke.WinUsb_ControlTransfer(_usb, setup, default, out _, null))
        {
            throw new IOException($"The loader's interface could not be reset: {new Win32Exception().Message}");
        }
    }

    private void TryResetInterface()
    {
        try
        {
            ResetInterface();
        }
        catch (IOException)
        {
            // The device may already be gone; the original failure is the one worth reporting.
        }
    }

    private static unsafe void Complete(uint errorCode, uint numBytes, NativeOverlapped* overlapped)
    {
        var op = (Transfer)ThreadPoolBoundHandle.GetNativeOverlappedState(overlapped)!;
        op.Finish(op.Bound!, (WIN32_ERROR)errorCode, numBytes);
    }

    private sealed unsafe class Transfer(MemoryHandle pin)
    {
        private readonly TaskCompletionSource<(WIN32_ERROR, uint)> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();
        private bool _finished;

        public MemoryHandle Pin = pin;

        public NativeOverlapped* Overlapped;

        public ThreadPoolBoundHandle? Bound;

        public Task<(WIN32_ERROR Error, uint Bytes)> Task => _completion.Task;

        public void Finish(ThreadPoolBoundHandle bound, WIN32_ERROR error, uint bytes)
        {
            lock (_gate)
            {
                if (_finished)
                {
                    return;
                }

                _finished = true;
            }

            bound.FreeNativeOverlapped(Overlapped);
            Pin.Dispose();
            _completion.TrySetResult((error, bytes));
        }

        public void Cancel(SafeFileHandle file)
        {
            // Under the gate, so an OVERLAPPED already freed (and possibly reused) is never cancelled.
            lock (_gate)
            {
                if (!_finished)
                {
                    PInvoke.CancelIoEx(file, Overlapped);
                }
            }
        }
    }
}

/// <summary>Finds the serial of a loader interface through Configuration Manager (docs/service/23-pod-firmware-update.md §23.2).</summary>
[SupportedOSPlatform("windows8.0")]
internal static unsafe class LoaderDeviceResolver
{
    public static string? ResolveSerial(string interfacePath, out bool composite) => ResolveSerial(interfacePath, out composite, out _);

    /// <param name="deviceId">The device instance ID the serial was looked for in, for a log line when there is none.</param>
    public static string? ResolveSerial(string interfacePath, out bool composite, out string? deviceId)
    {
        composite = false;
        deviceId = null;
        if (ReadInterfaceInstanceId(interfacePath) is not { } instanceId)
        {
            return null;
        }

        composite = LoaderSerial.IsComposite(instanceId);
        deviceId = composite ? ReadParentInstanceId(instanceId) : instanceId;
        return LoaderSerial.FromInstanceIds(instanceId, composite ? deviceId : null);
    }

    private static string? ReadInterfaceInstanceId(string interfacePath)
    {
        Span<byte> buffer = stackalloc byte[512];
        var size = (uint)buffer.Length;
        var result = PInvoke.CM_Get_Device_Interface_Property(interfacePath, in PInvoke.DEVPKEY_Device_InstanceId, out var type, buffer, ref size, 0);
        if (result != CONFIGRET.CR_SUCCESS || type != DEVPROPTYPE.DEVPROP_TYPE_STRING || size < 2)
        {
            return null;
        }

        var text = MemoryMarshal.Cast<byte, char>(buffer[..(int)size]);
        var end = text.IndexOf('\0');
        return end == 0 ? null : new string(end < 0 ? text : text[..end]);
    }

    private static string? ReadParentInstanceId(string instanceId)
    {
        uint devInst;
        fixed (char* id = instanceId)
        {
            if (PInvoke.CM_Locate_DevNode(out devInst, new PWSTR(id), CM_LOCATE_DEVNODE_FLAGS.CM_LOCATE_DEVNODE_NORMAL) != CONFIGRET.CR_SUCCESS)
            {
                return null;
            }
        }

        if (PInvoke.CM_Get_Parent(out var parent, devInst, 0) != CONFIGRET.CR_SUCCESS
            || PInvoke.CM_Get_Device_ID_Size(out var length, parent, 0) != CONFIGRET.CR_SUCCESS)
        {
            return null;
        }

        Span<char> chars = stackalloc char[(int)length + 1];
        if (PInvoke.CM_Get_Device_IDW(parent, chars, 0) != CONFIGRET.CR_SUCCESS)
        {
            return null;
        }

        var end = chars.IndexOf('\0');
        return new string(end < 0 ? chars : chars[..end]);
    }
}
