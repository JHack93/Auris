using System.Text.Json.Nodes;
using Auris.PodTestBench.Devices;
using Auris.PodTestBench.Loader;
using Auris.PodTestBench.Observation;
using Auris.PodTestBench.Transport;

namespace Auris.PodTestBench.Tests;

public class DeviceLayerTests
{
    // picotool 2.3.1's `info -a` on a Pod in its loader, 2026-10-10 (trimmed to what is read).
    private static readonly string[] InfoOutput =
    [
        "Partition 0",
        " Program Information",
        "  none",
        "",
        "Partition 1",
        " Program Information",
        "  name:                auris_pod",
        "  version:             0.8.0",
        "  binary start:        0x10000000",
        "",
        " Build Information",
        "  sdk version:         2.3.1",
        "  build date:          Oct 10 2026",
        "",
        "Device Information",
        " type:                   RP2350",
        " boot type:              bootsel",
        " last booted partition:  partition 1",
        " flash size:             16384K",
    ];

    [Fact]
    public void PicotoolReport_ParsesIntoNestedSections()
    {
        var sections = LoaderClient.ParseSections(InfoOutput);

        Assert.Equal("0.8.0", sections["Partition 1"]!["Program Information"]!["version"]!.GetValue<string>());
        Assert.Equal("Oct 10 2026", sections["Partition 1"]!["Build Information"]!["build date"]!.GetValue<string>());
        Assert.Equal("partition 1", sections["Device Information"]!["last booted partition"]!.GetValue<string>());

        // An erased slot: a section with nothing in it but "none".
        Assert.Null(sections["Partition 0"]!["Program Information"]!["version"]);
    }

    [Fact]
    public void PodSerial_FromAnInterfacePath_IsUpperCased()
    {
        // Notification paths can arrive lower-cased; the descriptor's serial is upper-case.
        Assert.Equal("716F4DA814D79F65", UsbPods.SerialFromPath(@"\\?\usb#vid_1209&pid_4155#716f4da814d79f65#{c8ddaaa3-a0c3-4218-ba77-56904f1daaf7}"));
    }

    [Fact]
    public void InstanceId_FromAnInterfacePath()
    {
        Assert.Equal(@"USB\VID_2E8A&PID_000F&MI_01\7&2A1B3C&0&0001",
            DeviceNodes.InstanceIdFromPath(@"\\?\USB#VID_2E8A&PID_000F&MI_01#7&2A1B3C&0&0001#{bc7398c1-73cd-4cb7-98b8-913a8fca7bf6}"));
    }

    [Fact]
    public void ADeviceRecord_IsPartOfTheWaitableState()
    {
        var record = new DeviceRecord("716F4DA814D79F65", PodPresence.InLoader, null, @"\\?\USB#VID_2E8A&PID_000F#716F4DA814D79F65#{x}", false, null, 12.5, 2);
        var state = new JsonObject { ["devices"] = new JsonObject { [record.Serial] = record.ToJson() } };

        Assert.True(Condition.Parse("devices.716F4DA814D79F65.presence=InLoader").Holds(StatePath.Resolve(state, "devices.716F4DA814D79F65.presence")));

        // A path whose value is JSON null exists; a path that is not there does not.
        Assert.True(StatePath.TryResolve(state, "devices.716F4DA814D79F65.held", out var held));
        Assert.Null(held);
        Assert.False(StatePath.TryResolve(state, "devices.716F4DA814D79F65.nothing", out _));
    }
}
