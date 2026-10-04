using Auris.Service.Firmware;

namespace Auris.Service.Tests.Firmware;

/// <summary>docs/service/23-pod-firmware-update.md §23.2 — a loader is matched to its Pod by the serial it keeps.</summary>
public class LoaderSerialTests
{
    [Fact]
    public void FirmwareEnteredLoader_CarriesTheSerialInItsOwnInstanceId() =>
        Assert.Equal("716F4DA814D79F65", LoaderSerial.FromInstanceIds(@"USB\VID_2E8A&PID_000F\716F4DA814D79F65", null));

    [Fact]
    public void ButtonEnteredLoader_TakesTheSerialFromItsParent()
    {
        const string iface = @"USB\VID_2E8A&PID_000F&MI_01\B&378632BC&1&0001";

        Assert.True(LoaderSerial.IsComposite(iface));
        Assert.Equal("716F4DA814D79F65", LoaderSerial.FromInstanceIds(iface, @"USB\VID_2E8A&PID_000F\716F4DA814D79F65"));
    }

    [Theory]
    [InlineData(@"USB\VID_1209&PID_4155\716F4DA814D79F65")] // a running Auris Pod is not a loader
    [InlineData(@"USB\VID_2E8A&PID_000F\6&2EE9CFA9&0&0001")] // a serial Windows made up
    [InlineData(@"USB\VID_2E8A&PID_000F\")]
    public void AnythingElse_HasNoSerial(string instanceId) =>
        Assert.Null(LoaderSerial.FromInstanceIds(instanceId, null));

    [Fact]
    public void ButtonEnteredLoader_WhoseParentCannotBeRead_HasNoSerial() =>
        Assert.Null(LoaderSerial.FromInstanceIds(@"USB\VID_2E8A&PID_000F&MI_01\B&378632BC&1&0001", null));
}
