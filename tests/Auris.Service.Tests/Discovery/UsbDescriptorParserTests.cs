using System.Text;
using Auris.Service.Discovery.Usb;

namespace Auris.Service.Tests.Discovery;

public class UsbDescriptorParserTests
{
    // bLength, bDescriptorType, bcdUSB, class, subclass, protocol, bMaxPacketSize0, idVendor, idProduct, bcdDevice, iManufacturer, iProduct, iSerialNumber, bNumConfigurations
    private static readonly byte[] DeviceDescriptor = [18, 0x01, 0x00, 0x02, 0xEF, 0x02, 0x01, 64, 0x09, 0x12, 0x01, 0x00, 0x00, 0x01, 1, 2, 3, 1];

    [Fact]
    public void DeviceDescriptor_YieldsVidPidAndSerialIndex()
    {
        Assert.True(UsbDescriptorParser.TryParseDeviceDescriptor(DeviceDescriptor, out var descriptor));
        Assert.Equal(new UsbDeviceDescriptor(0x1209, 0x0001, 3), descriptor);
    }

    [Fact]
    public void DeviceDescriptor_RejectsTruncatedOrWrongType()
    {
        Assert.False(UsbDescriptorParser.TryParseDeviceDescriptor(DeviceDescriptor[..17], out _));
        var wrongType = (byte[])DeviceDescriptor.Clone();
        wrongType[1] = 0x02;
        Assert.False(UsbDescriptorParser.TryParseDeviceDescriptor(wrongType, out _));
    }

    [Fact]
    public void StringDescriptor_IsBoundedByBLength()
    {
        var text = Encoding.Unicode.GetBytes("AURIS-0042");
        byte[] descriptor = [(byte)(text.Length + 2), 0x03, .. text, 0xAA, 0xBB]; // trailing bytes beyond bLength

        Assert.True(UsbDescriptorParser.TryParseString(descriptor, out var serial));
        Assert.Equal("AURIS-0042", serial);
        Assert.False(UsbDescriptorParser.TryParseString([200, 0x03, 0x41, 0x00], out _)); // bLength past the data
        Assert.False(UsbDescriptorParser.TryParseString([5, 0x03, 0x41, 0x00, 0x42], out _)); // odd UTF-16 length
    }

    [Fact]
    public void LanguageTable_FallsBackToEnUs()
    {
        Assert.Equal(0x0410, UsbDescriptorParser.FirstLanguageId([4, 0x03, 0x10, 0x04]));
        Assert.Equal(UsbDescriptorParser.DefaultLanguageId, UsbDescriptorParser.FirstLanguageId([2, 0x03]));
    }

    [Fact]
    public void ControlPipes_AreTheFirstInterruptInAndOut_IgnoringBulk()
    {
        UsbPipeInfo[] pipes =
        [
            new(UsbPipeType.Bulk, 0x82, 64),      // reserved data channel
            new(UsbPipeType.Bulk, 0x02, 64),
            new(UsbPipeType.Interrupt, 0x81, 64),
            new(UsbPipeType.Interrupt, 0x01, 64),
        ];

        Assert.True(UsbDescriptorParser.TrySelectControlPipes(pipes, out var @in, out var @out));
        Assert.Equal(0x81, @in.EndpointAddress);
        Assert.Equal(0x01, @out.EndpointAddress);
        Assert.False(UsbDescriptorParser.TrySelectControlPipes(pipes[..3], out _, out _));
    }
}
