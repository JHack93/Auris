using System.Buffers.Binary;
using System.Text;

namespace Auris.Service.Discovery.Usb;

public enum UsbPipeType : byte
{
    Control = 0,
    Isochronous = 1,
    Bulk = 2,
    Interrupt = 3,
}

public readonly record struct UsbPipeInfo(UsbPipeType Type, byte EndpointAddress, ushort MaxPacketSize)
{
    public bool IsIn => (EndpointAddress & 0x80) != 0;
}

public readonly record struct UsbDeviceDescriptor(ushort VendorId, ushort ProductId, byte SerialNumberIndex);

/// <summary>Pure parsing of the USB descriptors Auris Service reads at discovery (docs/service/03-macro-architecture.md §3.2).</summary>
public static class UsbDescriptorParser
{
    public const byte DeviceDescriptorType = 0x01;
    public const byte StringDescriptorType = 0x03;
    public const int DeviceDescriptorLength = 18;
    public const ushort DefaultLanguageId = 0x0409; // en-US, used when a device publishes no language table

    public static bool TryParseDeviceDescriptor(ReadOnlySpan<byte> data, out UsbDeviceDescriptor descriptor)
    {
        descriptor = default;
        if (data.Length < DeviceDescriptorLength || data[0] < DeviceDescriptorLength || data[1] != DeviceDescriptorType)
        {
            return false;
        }

        descriptor = new UsbDeviceDescriptor(
            BinaryPrimitives.ReadUInt16LittleEndian(data[8..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[10..]),
            data[16]);
        return true;
    }

    /// <summary>String descriptor → UTF-16LE text. bLength bounds the content, never the transferred length alone.</summary>
    public static bool TryParseString(ReadOnlySpan<byte> data, out string value)
    {
        value = "";
        if (data.Length < 2 || data[1] != StringDescriptorType || data[0] < 2 || data[0] > data.Length || (data[0] & 1) != 0)
        {
            return false;
        }

        value = Encoding.Unicode.GetString(data[2..data[0]]);
        return true;
    }

    /// <summary>String descriptor zero holds the supported LANGIDs; the first one is used.</summary>
    public static ushort FirstLanguageId(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && data[1] == StringDescriptorType && data[0] >= 4 && data[0] <= data.Length
            ? BinaryPrimitives.ReadUInt16LittleEndian(data[2..])
            : DefaultLanguageId;

    /// <summary>
    /// The control channel is the interface's Interrupt IN/OUT pair (docs/root/05-interoperability.md §5.3). Endpoint numbers are the firmware's
    /// choice, so they are discovered rather than hard-coded — by type, never by "the last IN/OUT seen" (docs/service/22-first-real-pod-run.md §22).
    /// </summary>
    public static bool TrySelectControlPipes(IEnumerable<UsbPipeInfo> pipes, out UsbPipeInfo interruptIn, out UsbPipeInfo interruptOut) =>
        TrySelectPair(pipes, UsbPipeType.Interrupt, out interruptIn, out interruptOut);

    /// <summary>The Data channel: the interface's Bulk IN/OUT pair (docs/root/05-interoperability.md §5.3), found the same way.</summary>
    public static bool TrySelectDataPipes(IEnumerable<UsbPipeInfo> pipes, out UsbPipeInfo bulkIn, out UsbPipeInfo bulkOut) =>
        TrySelectPair(pipes, UsbPipeType.Bulk, out bulkIn, out bulkOut);

    private static bool TrySelectPair(IEnumerable<UsbPipeInfo> pipes, UsbPipeType type, out UsbPipeInfo pipeIn, out UsbPipeInfo pipeOut)
    {
        pipeIn = default;
        pipeOut = default;
        bool haveIn = false, haveOut = false;
        foreach (var pipe in pipes)
        {
            if (pipe.Type != type)
            {
                continue;
            }

            if (pipe.IsIn && !haveIn)
            {
                (pipeIn, haveIn) = (pipe, true);
            }
            else if (!pipe.IsIn && !haveOut)
            {
                (pipeOut, haveOut) = (pipe, true);
            }
        }

        return haveIn && haveOut;
    }
}
