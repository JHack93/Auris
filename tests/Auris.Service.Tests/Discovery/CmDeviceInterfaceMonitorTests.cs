using System.Runtime.Versioning;
using Auris.Service.Discovery.Usb;

namespace Auris.Service.Tests.Discovery;

/// <summary>
/// Smoke tests of the real Configuration Manager interop — registration, enumeration and multi-string parsing — without
/// any Auris hardware. They exercise the P/Invoke marshaling, not device behavior.
/// </summary>
[SupportedOSPlatform("windows8.0")]
public class CmDeviceInterfaceMonitorTests
{
    private static readonly Guid UsbHubInterface = new("f18a0e88-c30c-11d0-8815-00a0c906bed8"); // GUID_DEVINTERFACE_USB_HUB

    [Fact]
    public void Registration_AndUnregistration_Succeed()
    {
        var monitor = new CmDeviceInterfaceMonitor();
        monitor.Start(Guid.NewGuid(), _ => { }, _ => { });
        Assert.Throws<InvalidOperationException>(() => monitor.Start(Guid.NewGuid(), _ => { }, _ => { }));
        monitor.Dispose();
        monitor.Dispose(); // idempotent: the host disposes it once more at container teardown
    }

    [Fact]
    public void Enumeration_OfAnUnusedInterfaceClass_IsEmpty()
    {
        using var monitor = new CmDeviceInterfaceMonitor();
        Assert.Empty(monitor.EnumeratePresent(Guid.NewGuid()));
    }

    [Fact]
    public void Enumeration_ReturnsDevicePaths_ForAPopulatedInterfaceClass()
    {
        using var monitor = new CmDeviceInterfaceMonitor();
        var hubs = monitor.EnumeratePresent(UsbHubInterface); // any machine with USB has at least a root hub; a VM may have none
        Assert.All(hubs, path => Assert.StartsWith(@"\\?\", path));
    }

    [Fact]
    public void MultiString_IsSplitOnNulls()
    {
        Assert.Equal(["a", "bc"], CmDeviceInterfaceMonitor.ParseMultiString("a\0bc\0\0"));
        Assert.Empty(CmDeviceInterfaceMonitor.ParseMultiString("\0"));
        Assert.Empty(CmDeviceInterfaceMonitor.ParseMultiString(""));
    }
}
