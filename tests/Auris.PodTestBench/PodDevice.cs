using System.ComponentModel;
using Auris.Contracts.Protocol;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.Devices.Usb;
using Windows.Win32.Storage.FileSystem;

namespace Auris.PodTestBench;

/// <summary>One endpoint of the Pod's single interface, as WinUSB reports it.</summary>
internal readonly record struct PipeInfo(byte PipeId, USBD_PIPE_TYPE Type, ushort MaxPacketSize, byte Interval)
{
    public bool IsIn => (PipeId & 0x80) != 0;

    public override string ToString() =>
        $"0x{PipeId:X2}  {(IsIn ? "IN " : "OUT")}  {Type.ToString().Replace("UsbdPipeType", string.Empty),-9}  max {MaxPacketSize}  interval {Interval}";
}

/// <summary>
/// A real Auris Pod over WinUSB — blocking I/O (no overlapped/thread-pool machinery, unlike
/// Auris.Service's <c>WinUsbPodTransport</c>): a debug tool has no need for production-grade
/// async, only for correctness. Mirrors the discovery/open shape of
/// <c>UsbPodDiscovery</c>/<c>WinUsbPodDeviceOpener</c> (src/Auris.Service/Discovery/Usb/)
/// against the same shared <see cref="PodIdentityPolicy"/> Service itself uses.
/// </summary>
/// <remarks>
/// The Pod is a single non-composite interface carrying four endpoints (src/Auris.Pod/CLAUDE.md
/// §2.1, docs/pod/02-usb-transport.md §2.3), so one <c>WinUsb_Initialize</c> yields all four pipes on one handle. This bench
/// drives only the Control (Interrupt) pair; the Data (Bulk) pair has no v1 logic behind it.
/// </remarks>
internal sealed unsafe class PodDevice : IDisposable
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;

    private readonly SafeFileHandle _file;
    private readonly WinUsb_FreeSafeHandle _usb;
    private readonly byte _pipeIn;
    private readonly byte _pipeOut;

    private PodDevice(
        SafeFileHandle file,
        WinUsb_FreeSafeHandle usb,
        byte pipeIn,
        byte pipeOut,
        PodIdentity identity,
        IReadOnlyList<PipeInfo> pipes)
    {
        _file = file;
        _usb = usb;
        _pipeIn = pipeIn;
        _pipeOut = pipeOut;
        Identity = identity;
        Pipes = pipes;
    }

    public PodIdentity Identity { get; }

    /// <summary>Every pipe the interface exposes, in the order WinUSB reports them.</summary>
    public IReadOnlyList<PipeInfo> Pipes { get; }

    /// <summary>The Control-channel Interrupt pipes this bench actually talks over.</summary>
    public byte ControlPipeIn => _pipeIn;

    public byte ControlPipeOut => _pipeOut;

    /// <summary>Enumerates present devices publishing <see cref="PodIdentityPolicy.DeviceInterfaceGuid"/>.</summary>
    public static IReadOnlyList<string> FindDevicePaths()
    {
        var interfaceClass = PodIdentityPolicy.DeviceInterfaceGuid;
        while (true)
        {
            var result = PInvoke.CM_Get_Device_Interface_List_Size(
                out var length, in interfaceClass, default, CM_GET_DEVICE_INTERFACE_LIST_FLAGS.CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
            if (result != CONFIGRET.CR_SUCCESS)
            {
                throw new InvalidOperationException($"CM_Get_Device_Interface_List_Size failed: {result}.");
            }

            var buffer = new char[Math.Max(length, 1)];
            fixed (char* chars = buffer)
            {
                result = PInvoke.CM_Get_Device_Interface_List(
                    in interfaceClass, default, chars, (uint)buffer.Length, CM_GET_DEVICE_INTERFACE_LIST_FLAGS.CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
            }

            if (result == CONFIGRET.CR_BUFFER_SMALL)
            {
                continue; // an interface arrived between the two calls
            }

            if (result != CONFIGRET.CR_SUCCESS)
            {
                throw new InvalidOperationException($"CM_Get_Device_Interface_List failed: {result}.");
            }

            return ParseMultiString(buffer);
        }
    }

    public static PodDevice Open(string devicePath)
    {
        var file = PInvoke.CreateFile(
            devicePath,
            GenericRead | GenericWrite,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            // FILE_FLAG_OVERLAPPED is mandatory: WinUSB uses overlapped I/O internally, and
            // WinUsb_Initialize rejects a synchronous handle with ERROR_INVALID_HANDLE (6) —
            // which reads like a bug in the caller's handle plumbing rather than a missing flag.
            // The blocking Read/WritePipe calls below stay legal: passing a null OVERLAPPED makes
            // WinUSB allocate and wait on its own, per call, so different pipes stay independent.
            FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OVERLAPPED,
            null);
        if (file.IsInvalid)
        {
            var error = new Win32Exception();
            file.Dispose();
            throw error;
        }

        WinUsb_FreeSafeHandle? usb = null;
        try
        {
            if (!PInvoke.WinUsb_Initialize(file, out usb))
            {
                throw new Win32Exception();
            }

            var identity = ReadIdentity(usb);
            if (!PodIdentityPolicy.IsAurisPod(in identity, out var rejection))
            {
                throw new InvalidOperationException($"Device at '{devicePath}' is not an Auris Pod: {rejection}.");
            }

            if (!PInvoke.WinUsb_QueryInterfaceSettings(usb, 0, out var settings))
            {
                throw new Win32Exception();
            }

            // Select by endpoint TYPE, not by position. The interface carries an Interrupt pair
            // (Control) and a Bulk pair (Data); "last IN / last OUT seen" would silently pick the
            // Bulk pair — the wrong channel, with no error anywhere.
            byte pipeIn = 0, pipeOut = 0;
            var pipes = new List<PipeInfo>(settings.bNumEndpoints);
            for (byte i = 0; i < settings.bNumEndpoints; i++)
            {
                if (!PInvoke.WinUsb_QueryPipe(usb, 0, i, out var pipe))
                {
                    throw new Win32Exception();
                }

                pipes.Add(new PipeInfo(pipe.PipeId, pipe.PipeType, pipe.MaximumPacketSize, pipe.Interval));

                if (pipe.PipeType != USBD_PIPE_TYPE.UsbdPipeTypeInterrupt)
                {
                    continue;
                }

                if ((pipe.PipeId & 0x80) != 0)
                {
                    pipeIn = pipe.PipeId;
                }
                else
                {
                    pipeOut = pipe.PipeId;
                }
            }

            if (pipeIn == 0 || pipeOut == 0)
            {
                var found = pipes.Count == 0 ? "none" : string.Join(", ", pipes.Select(p => $"0x{p.PipeId:X2} {p.Type}"));
                throw new InvalidOperationException(
                    $"No Interrupt IN/OUT pipe pair on the interface (found: {found}). Expected the Control channel at 0x01/0x81.");
            }

            return new PodDevice(file, usb, pipeIn, pipeOut, identity, pipes);
        }
        catch
        {
            usb?.Dispose();
            file.Dispose();
            throw;
        }
    }

    /// <summary>Blocking. Returns the number of bytes received (0 on a zero-length packet).</summary>
    public int ReadFrame(Span<byte> buffer)
    {
        // WinUsb_ReadPipe/WritePipe take the raw WINUSB_INTERFACE_HANDLE, not the SafeHandle
        // wrapper — AddRef/Release must wrap the actual native call, same as Auris.Service's
        // WinUsbPodTransport, so the handle can't be finalized out from under an in-flight call.
        // (A helper that takes the call as a delegate can't do this: taking &read inside a
        // lambda that captures it is a compile error — CS1686 — so this stays inline.)
        var addedRef = false;
        _usb.DangerousAddRef(ref addedRef);
        try
        {
            var handle = (WINUSB_INTERFACE_HANDLE)_usb.DangerousGetHandle();
            uint read = 0;
            fixed (byte* data = buffer)
            {
                if (!PInvoke.WinUsb_ReadPipe(handle, _pipeIn, data, (uint)buffer.Length, &read, null))
                {
                    throw new Win32Exception();
                }
            }

            return (int)read;
        }
        finally
        {
            if (addedRef)
            {
                _usb.DangerousRelease();
            }
        }
    }

    /// <summary>Blocking.</summary>
    public void WriteFrame(ReadOnlySpan<byte> frame)
    {
        var addedRef = false;
        _usb.DangerousAddRef(ref addedRef);
        try
        {
            var handle = (WINUSB_INTERFACE_HANDLE)_usb.DangerousGetHandle();
            uint written = 0;
            fixed (byte* data = frame)
            {
                // LengthTransferred may only be null for an ASYNCHRONOUS transfer (non-null
                // Overlapped). Passing null for both makes winusb.dll dereference it anyway and
                // take the process down with an access violation, not an error return.
                if (!PInvoke.WinUsb_WritePipe(handle, _pipeOut, data, (uint)frame.Length, &written, null))
                {
                    throw new Win32Exception();
                }
            }

            if (written != frame.Length)
            {
                throw new IOException($"Short write on pipe 0x{_pipeOut:X2}: {written} of {frame.Length} bytes.");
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

    public void Dispose()
    {
        _usb.Dispose();
        _file.Dispose();
    }

    private static PodIdentity ReadIdentity(WinUsb_FreeSafeHandle usb)
    {
        Span<byte> buffer = stackalloc byte[255];
        const byte deviceDescriptorType = 1;
        const byte stringDescriptorType = 3;

        if (!PInvoke.WinUsb_GetDescriptor(usb, deviceDescriptorType, 0, 0, buffer, out var length) || length < 18)
        {
            throw new InvalidDataException("Unreadable USB device descriptor.");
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

    private static IReadOnlyList<string> ParseMultiString(ReadOnlySpan<char> buffer)
    {
        var paths = new List<string>();
        while (!buffer.IsEmpty && buffer[0] != '\0')
        {
            var end = buffer.IndexOf('\0');
            if (end < 0)
            {
                end = buffer.Length;
            }

            paths.Add(new string(buffer[..end]));
            buffer = buffer[Math.Min(end + 1, buffer.Length)..];
        }

        return paths;
    }
}
