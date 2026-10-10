using Auris.Contracts.Protocol;

namespace Auris.PodTestBench.Transport;

/// <summary>A running Pod's device interface, as Windows lists it.</summary>
public sealed record UsbPodInterface(string Path, string? Serial);

/// <summary>Running Auris Pods on USB: listed by their device interface (docs/pod/02-usb-transport.md §2.2), opened over WinUSB.</summary>
public static class UsbPods
{
    /// <summary>Present Pod interfaces. The serial is read from the path (<c>\\?\USB#VID_1209&amp;PID_4155#&lt;serial&gt;#{…}</c>), so listing opens nothing.</summary>
    public static IReadOnlyList<UsbPodInterface> List() =>
        DeviceInterfaces.Present(PodIdentityPolicy.DeviceInterfaceGuid).Select(p => new UsbPodInterface(p, SerialFromPath(p))).ToList();

    /// <summary>Opens the Pod with <paramref name="serial"/>, or the only one present when none is named.</summary>
    public static IBenchTransport Open(string? serial = null)
    {
        var pods = List();
        var pod = serial is null
            ? pods.Count switch
            {
                0 => throw new BenchException("no Auris Pod is running on USB (none publishes the Pod's device interface)"),
                1 => pods[0],
                _ => throw new BenchException($"{pods.Count} Pods are present ({string.Join(", ", pods.Select(p => p.Serial))}); name one with its serial"),
            }
            : pods.FirstOrDefault(p => string.Equals(p.Serial, serial, StringComparison.OrdinalIgnoreCase))
                ?? throw new BenchException($"no running Pod with serial {serial}" + (pods.Count == 0 ? "" : $"; present: {string.Join(", ", pods.Select(p => p.Serial))}"));
        return WinUsbTransport.Open(pod.Path);
    }

    public static string? SerialFromPath(string path)
    {
        var parts = path.Split('#');
        return parts.Length >= 3 ? parts[2].ToUpperInvariant() : null; // notification paths can come lower-cased
    }
}
