using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Auris.Spikes.Picoboot;

// Just enough Win32 for the spike: list device interfaces, open one, drive it through WinUSB.
internal static partial class Native
{
    public const uint CrSuccess = 0;
    public const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    public const uint FileShareReadWrite = 0x3, OpenExisting = 3;
    public const uint FileAttributeNormal = 0x80, FileFlagOverlapped = 0x40000000;
    public const uint PipeTransferTimeout = 0x03;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct SetupPacket
    {
        public byte RequestType;
        public byte Request;
        public ushort Value;
        public ushort Index;
        public ushort Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PipeInformation
    {
        public int PipeType;
        public byte PipeId;
        public ushort MaximumPacketSize;
        public byte Interval;
    }

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
    public static partial uint GetInterfaceListSize(out uint length, in Guid interfaceClass, nint deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_ListW")]
    public static partial uint GetInterfaceList(in Guid interfaceClass, nint deviceId, [Out] byte[] buffer, uint length, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("winusb.dll", EntryPoint = "WinUsb_Initialize", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool Initialize(SafeFileHandle device, out nint winUsb);

    [LibraryImport("winusb.dll", EntryPoint = "WinUsb_Free")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool Free(nint winUsb);

    [LibraryImport("winusb.dll", EntryPoint = "WinUsb_QueryInterfaceSettings", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool QueryInterfaceSettings(nint winUsb, byte alternate, [Out] byte[] descriptor);

    [LibraryImport("winusb.dll", EntryPoint = "WinUsb_QueryPipe", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool QueryPipe(nint winUsb, byte alternate, byte index, out PipeInformation pipe);

    [LibraryImport("winusb.dll", EntryPoint = "WinUsb_SetPipePolicy", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetPipePolicy(nint winUsb, byte pipeId, uint policy, uint length, in uint value);

    [LibraryImport("winusb.dll", EntryPoint = "WinUsb_ControlTransfer", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ControlTransfer(nint winUsb, SetupPacket setup, [Out] byte[]? buffer, uint length, out uint transferred, nint overlapped);

    [LibraryImport("winusb.dll", EntryPoint = "WinUsb_WritePipe", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WritePipe(nint winUsb, byte pipeId, byte[] buffer, uint length, out uint transferred, nint overlapped);

    [LibraryImport("winusb.dll", EntryPoint = "WinUsb_ReadPipe", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadPipe(nint winUsb, byte pipeId, [Out] byte[] buffer, uint length, out uint transferred, nint overlapped);
}
