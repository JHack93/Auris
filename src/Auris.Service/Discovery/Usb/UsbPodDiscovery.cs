using System.Threading.Channels;
using Auris.Contracts.Protocol;
using Auris.Service.Hosting;
using Auris.Service.Pods;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auris.Service.Discovery.Usb;

/// <summary>Live arrival/removal of one device interface class (CM_Register_Notification, §3.2). Callbacks may run on any thread.</summary>
public interface IUsbDeviceInterfaceMonitor : IDisposable
{
    void Start(Guid interfaceClass, Action<string> arrived, Action<string> removed);

    IReadOnlyList<string> EnumeratePresent(Guid interfaceClass);
}

/// <summary>An opened USB device whose descriptors have been read but whose control channel is not in use yet.</summary>
public interface IUsbPodDeviceHandle : IDisposable
{
    PodIdentity Identity { get; }

    /// <summary>Hands the opened device over to a transport. The handle must not be disposed afterwards.</summary>
    IPodTransport CreateTransport(TimeSpan handshakeTimeout);
}

public interface IUsbPodDeviceOpener
{
    /// <summary>Opens a device interface path and reads its identity from the USB descriptors. Throws when it cannot.</summary>
    IUsbPodDeviceHandle Open(string devicePath);
}

/// <summary>
/// Real hardware discovery source (src/Auris.Service/CLAUDE.md §3.2, §9). Arrivals and removals are serialized through
/// one queue, so an enumeration snapshot and a live event for the same interface path merge, and a removal can never
/// be processed ahead of the arrival it undoes. The native calls live behind <see cref="IUsbDeviceInterfaceMonitor"/>
/// and <see cref="IUsbPodDeviceOpener"/>; everything here is plain logic.
/// </summary>
public sealed class UsbPodDiscovery(
    IUsbDeviceInterfaceMonitor monitor,
    IUsbPodDeviceOpener opener,
    IOptions<AurisOptions> options,
    ILogger<UsbPodDiscovery> logger) : IPodDiscoverySource
{
    private readonly Channel<UsbEvent> _events = Channel.CreateUnbounded<UsbEvent>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<string, (string Serial, IPodTransport Transport)> _attached = new(StringComparer.OrdinalIgnoreCase);
    private Task _loop = Task.CompletedTask;
    private IPodDiscoverySink? _sink;

    public string Name => "winusb";

    public async Task StartAsync(IPodDiscoverySink sink, CancellationToken cancellationToken)
    {
        _sink = sink;
        _loop = Task.Run(ProcessAsync, CancellationToken.None);

        var interfaceClass = PodIdentityPolicy.DeviceInterfaceGuid;
        monitor.Start(interfaceClass, path => Post(UsbEventKind.Arrived, path), path => Post(UsbEventKind.Removed, path));
        foreach (var path in monitor.EnumeratePresent(interfaceClass))
        {
            Post(UsbEventKind.Arrived, path);
        }

        // "Enumeration reported" means processed, not merely queued (§7 step 3 reconciles right after).
        var enumerated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _events.Writer.TryWrite(new UsbEvent(UsbEventKind.Marker, "", enumerated));
        await enumerated.Task.WaitAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        monitor.Dispose(); // unregisters; in-flight callbacks finish first
        _events.Writer.TryComplete();
        await _loop.WaitAsync(cancellationToken);
        _sink = null;
    }

    private void Post(UsbEventKind kind, string path) => _events.Writer.TryWrite(new UsbEvent(kind, path, null));

    private async Task ProcessAsync()
    {
        await foreach (var e in _events.Reader.ReadAllAsync())
        {
            try
            {
                switch (e.Kind)
                {
                    case UsbEventKind.Arrived:
                        OnArrived(e.Path);
                        break;
                    case UsbEventKind.Removed:
                        OnRemoved(e.Path);
                        break;
                    case UsbEventKind.Marker:
                        e.Marker!.TrySetResult();
                        break;
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "USB discovery failed handling {Kind} for {Path}", e.Kind, e.Path);
            }
        }
    }

    private void OnArrived(string path)
    {
        if (_attached.ContainsKey(path))
        {
            return; // enumeration and live notification reported the same interface
        }

        IUsbPodDeviceHandle device;
        try
        {
            device = opener.Open(path);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not open USB device {Path}", path);
            return;
        }

        var identity = device.Identity;
        if (!PodIdentityPolicy.IsAurisPod(in identity, out var rejection))
        {
            // §9: a device that is not an Auris Pod is never surfaced — no state, only a debug note.
            logger.LogDebug("Ignoring USB device {Path}: {Reason}", path, rejection);
            device.Dispose();
            return;
        }

        IPodTransport transport;
        try
        {
            transport = device.CreateTransport(options.Value.Pod.HandshakeTimeout);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Auris Pod {Serial} at {Path} has no usable control channel", identity.Serial, path);
            device.Dispose();
            return;
        }

        _attached.Add(path, (identity.Serial, transport));
        logger.LogInformation("USB Pod {Serial} discovered at {Path}", identity.Serial, path);
        _sink?.OnPodArrived(identity.Serial, transport);
    }

    private void OnRemoved(string path)
    {
        if (_attached.Remove(path, out var pod))
        {
            logger.LogInformation("USB Pod {Serial} removed", pod.Serial);
            _sink?.OnPodDeparted(pod.Serial, pod.Transport);
        }
    }

    private enum UsbEventKind
    {
        Arrived,
        Removed,
        Marker,
    }

    private readonly record struct UsbEvent(UsbEventKind Kind, string Path, TaskCompletionSource? Marker);
}
