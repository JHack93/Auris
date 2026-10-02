using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Auris.Spikes.Picoboot;

// The RP2350 boot ROM's PICOBOOT interface, over WinUSB. Protocol from pico-sdk's boot/picoboot.h:
// a 32-byte command on the OUT endpoint, optional data in its direction, then a zero-length ack in the
// opposite direction. Errors stall the endpoint; IF_RESET (a vendor control request) clears that.
internal sealed class Picoboot : IDisposable
{
    // The interface GUID the boot ROM declares in its own MS OS descriptors (read from the registry on the
    // work PC, Enum\USB\VID_2E8A&PID_000F\<serial>\Device Parameters).
    public static readonly Guid InterfaceGuid = new("bc7398c1-73cd-4cb7-98b8-913a8fca7bf6");

    private const uint Magic = 0x431fd10b;
    private const byte IfReset = 0x41;

    public const byte CmdExclusiveAccess = 0x01, CmdFlashErase = 0x03, CmdRead = 0x84, CmdWrite = 0x05,
        CmdExitXip = 0x06, CmdReboot2 = 0x0a;

    private readonly SafeFileHandle _device;
    private readonly nint _winUsb;
    private readonly byte _interface, _out, _in;
    private uint _token = 1;

    private Picoboot(SafeFileHandle device, nint winUsb, byte iface, byte outPipe, byte inPipe)
    {
        (_device, _winUsb, _interface, _out, _in) = (device, winUsb, iface, outPipe, inPipe);
    }

    public string Path { get; private init; } = "";

    public static IReadOnlyList<string> List()
    {
        var guid = InterfaceGuid;
        if (Native.GetInterfaceListSize(out var length, in guid, 0, 0) != Native.CrSuccess || length <= 1) return [];
        var buffer = new byte[length * 2]; // length is in UTF-16 characters
        if (Native.GetInterfaceList(in guid, 0, buffer, length, 0) != Native.CrSuccess) return [];
        return System.Text.Encoding.Unicode.GetString(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    public static Picoboot Open(string path)
    {
        var device = Native.CreateFile(path, Native.GenericRead | Native.GenericWrite, Native.FileShareReadWrite, 0,
            Native.OpenExisting, Native.FileAttributeNormal | Native.FileFlagOverlapped, 0);
        if (device.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError(), $"CreateFile {path}");
        if (!Native.Initialize(device, out var winUsb)) { device.Dispose(); throw Last("WinUsb_Initialize"); }

        var descriptor = new byte[9];
        if (!Native.QueryInterfaceSettings(winUsb, 0, descriptor)) throw Last("QueryInterfaceSettings");
        byte outPipe = 0, inPipe = 0;
        for (byte i = 0; i < descriptor[4]; i++)
        {
            if (!Native.QueryPipe(winUsb, 0, i, out var pipe)) throw Last("QueryPipe");
            if ((pipe.PipeId & 0x80) != 0) inPipe = pipe.PipeId; else outPipe = pipe.PipeId;
        }
        if (outPipe == 0 || inPipe == 0) throw new InvalidOperationException("PICOBOOT interface lacks a bulk pipe pair");

        foreach (var pipe in new[] { outPipe, inPipe })
        {
            uint timeoutMs = 10_000;
            if (!Native.SetPipePolicy(winUsb, pipe, Native.PipeTransferTimeout, sizeof(uint), in timeoutMs)) throw Last("SetPipePolicy");
        }
        var picoboot = new Picoboot(device, winUsb, descriptor[2], outPipe, inPipe) { Path = path };
        picoboot.Reset();
        return picoboot;
    }

    public void Reset()
    {
        var setup = new Native.SetupPacket { RequestType = 0x41, Request = IfReset, Index = _interface };
        if (!Native.ControlTransfer(_winUsb, setup, null, 0, out _, 0)) throw Last("IF_RESET");
    }

    public void ExclusiveAccess() => Command(CmdExclusiveAccess, [1], 0);
    public void ExitXip() => Command(CmdExitXip, [], 0);

    public void Erase(uint address, uint size) => Command(CmdFlashErase, Range(address, size), 0);

    public void Write(uint address, byte[] data) => Command(CmdWrite, Range(address, (uint)data.Length), (uint)data.Length, data);

    public byte[] Read(uint address, uint size)
    {
        var data = new byte[size];
        Command(CmdRead, Range(address, size), size, data);
        return data;
    }

    // flags 0 = normal boot; the ROM answers before it reboots, after delayMs.
    public void Reboot(uint flags, uint delayMs, uint p0 = 0, uint p1 = 0)
    {
        var args = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(args, flags);
        BinaryPrimitives.WriteUInt32LittleEndian(args.AsSpan(4), delayMs);
        BinaryPrimitives.WriteUInt32LittleEndian(args.AsSpan(8), p0);
        BinaryPrimitives.WriteUInt32LittleEndian(args.AsSpan(12), p1);
        Command(CmdReboot2, args, 0);
    }

    private static byte[] Range(uint address, uint size)
    {
        var args = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(args, address);
        BinaryPrimitives.WriteUInt32LittleEndian(args.AsSpan(4), size);
        return args;
    }

    private void Command(byte id, byte[] args, uint transferLength, byte[]? data = null)
    {
        var cmd = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(cmd, Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(cmd.AsSpan(4), _token++);
        cmd[8] = id;
        cmd[9] = (byte)args.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(cmd.AsSpan(12), transferLength);
        args.CopyTo(cmd, 16);
        WriteAll(cmd);

        var isIn = (id & 0x80) != 0;
        if (transferLength > 0)
        {
            if (isIn) ReadAll(data!); else WriteAll(data!);
        }

        // The ack runs opposite to the data: the host reads a ZLP after an OUT command, sends one after an IN.
        if (isIn)
        {
            if (!Native.WritePipe(_winUsb, _out, [], 0, out _, 0)) throw Last($"ack 0x{id:x2}");
        }
        else
        {
            var zlp = new byte[64];
            if (!Native.ReadPipe(_winUsb, _in, zlp, (uint)zlp.Length, out var got, 0)) throw Last($"ack 0x{id:x2}");
            if (got != 0) throw new InvalidOperationException($"command 0x{id:x2}: expected a zero-length ack, got {got} bytes");
        }
    }

    private void WriteAll(byte[] buffer)
    {
        if (!Native.WritePipe(_winUsb, _out, buffer, (uint)buffer.Length, out var sent, 0)) throw Last("WritePipe");
        if (sent != buffer.Length) throw new InvalidOperationException($"short write: {sent} of {buffer.Length}");
    }

    private void ReadAll(byte[] buffer)
    {
        if (!Native.ReadPipe(_winUsb, _in, buffer, (uint)buffer.Length, out var got, 0)) throw Last("ReadPipe");
        if (got != buffer.Length) throw new InvalidOperationException($"short read: {got} of {buffer.Length}");
    }

    private static Win32Exception Last(string what) => new(Marshal.GetLastPInvokeError(), what);

    public void Dispose()
    {
        Native.Free(_winUsb);
        _device.Dispose();
    }
}
