using System.Threading.Channels;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Diagnostics;
using Auris.Service.Hosting;
using Auris.Service.Pods;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auris.Service.Discovery.Usb;

/// <summary>Live arrival/removal of one device interface class (CM_Register_Notification, docs/service/03-macro-architecture.md §3.2). Callbacks may run on any thread.</summary>
public interface IUsbDeviceInterfaceMonitor : IDisposable
{
    void Start(Guid interfaceClass, Action<string> arrived, Action<string> removed);

    IReadOnlyList<string> EnumeratePresent(Guid interfaceClass);
}

/// <summary>
/// What the PnP manager can say about a device we hold an open handle to (docs/service/03-macro-architecture.md §3.2). These arrive only for a handle the
/// transport has registered for; an ordinary unplug is reported as an interface removal instead and never appears here.
/// </summary>
public enum UsbDeviceLifecycle
{
    /// <summary>
    /// Something asked to remove or disable the device and Windows is asking whether we will let go. The handle has
    /// **already been closed** by the time this is reported — the answer has to be given inside the PnP callback, and
    /// the only answer that avoids "you must reboot" is to close and allow.
    /// </summary>
    QueryRemove,

    /// <summary>The removal was vetoed by someone else after we had already let go, so the device is still here and needs reopening.</summary>
    QueryRemoveFailed,

    /// <summary>The removal is going ahead. The handle is closed; the interface-removal notification normally follows.</summary>
    RemovePending,
}

/// <summary>An opened USB device whose descriptors have been read but whose control channel is not in use yet.</summary>
public interface IUsbPodDeviceHandle : IDisposable
{
    PodIdentity Identity { get; }

    /// <summary>
    /// Hands the opened device over to a transport. The handle must not be disposed afterwards.
    /// <paramref name="onLifecycle"/> is invoked from a PnP callback on an arbitrary thread and must return promptly —
    /// it is expected only to queue work, never to perform teardown inline.
    /// </summary>
    IPodTransport CreateTransport(TimeSpan handshakeTimeout, Action<UsbDeviceLifecycle> onLifecycle);
}

public interface IUsbPodDeviceOpener
{
    /// <summary>Opens a device interface path and reads its identity from the USB descriptors. Throws when it cannot.</summary>
    IUsbPodDeviceHandle Open(string devicePath);
}

/// <summary>
/// Real hardware discovery source (docs/service/03-macro-architecture.md §3.2, docs/service/09-debug-bridge.md §9). Arrivals and removals are serialized through
/// one queue, so an enumeration snapshot and a live event for the same interface path merge, and a removal can never
/// be processed ahead of the arrival it undoes. The native calls live behind <see cref="IUsbDeviceInterfaceMonitor"/>
/// and <see cref="IUsbPodDeviceOpener"/>; everything here is plain logic.
/// </summary>
public sealed class UsbPodDiscovery(
    IUsbDeviceInterfaceMonitor monitor,
    IUsbPodDeviceOpener opener,
    IOptions<AurisOptions> options,
    ServiceDiagnostics diagnostics,
    ILogger<UsbPodDiscovery> logger) : IPodDiscoverySource
{
    private Channel<UsbEvent> _events = CreateChannel();
    private readonly Dictionary<string, (string Serial, IPodTransport Transport)> _attached = new(StringComparer.OrdinalIgnoreCase);
    private Task _loop = Task.CompletedTask;
    private IPodDiscoverySink? _sink;
    private volatile bool _stopping;

    public string Name => "winusb";

    public async Task StartAsync(IPodDiscoverySink sink, CancellationToken cancellationToken)
    {
        _sink = sink;
        _stopping = false;
        if (_events.Reader.Completion.IsCompleted)
        {
            _events = CreateChannel(); // a restart after a stop (docs/service/21-pipe-surface-audit.md §21 re-enumerate of a dead source)
        }

        _loop = Task.Run(ProcessAsync, CancellationToken.None);
        // docs/service/21-pipe-surface-audit.md §21: the loop only ends on its own if something escaped its per-event catch. Observed by continuation, not by
        // checking on it, and reported so `health` stops saying "running" about a source that hears nothing.
        _ = _loop.ContinueWith(
            loop =>
            {
                if (!_stopping)
                {
                    sink.OnSourceFailed(Name, loop.Exception?.GetBaseException().Message ?? "The USB event loop ended unexpectedly.");
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        var interfaceClass = PodIdentityPolicy.DeviceInterfaceGuid;
        monitor.Start(interfaceClass, path => Post(UsbEventKind.Arrived, path), path => Post(UsbEventKind.Removed, path));
        foreach (var path in monitor.EnumeratePresent(interfaceClass))
        {
            Post(UsbEventKind.Arrived, path);
        }

        // "Enumeration reported" means processed, not merely queued (docs/service/07-startup.md §7 step 3 reconciles right after).
        var enumerated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _events.Writer.TryWrite(new UsbEvent(UsbEventKind.Marker, "", enumerated, null));
        await enumerated.Task.WaitAsync(cancellationToken);
    }

    public bool CanReenumerate => true;

    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21: re-reports every interface currently present. <see cref="OnArrived"/> skips paths already attached, so this
    /// costs nothing for the Pods the service already has and picks up any it missed — the recovery the service
    /// otherwise only performs by restarting.
    /// </summary>
    public async Task ReenumerateAsync(CancellationToken cancellationToken)
    {
        foreach (var path in monitor.EnumeratePresent(PodIdentityPolicy.DeviceInterfaceGuid))
        {
            Post(UsbEventKind.Arrived, path);
        }

        var enumerated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _events.Writer.TryWrite(new UsbEvent(UsbEventKind.Marker, "", enumerated, null));
        await enumerated.Task.WaitAsync(cancellationToken);
    }

    private static Channel<UsbEvent> CreateChannel() =>
        Channel.CreateUnbounded<UsbEvent>(new UnboundedChannelOptions { SingleReader = true });

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping = true;
        monitor.Dispose(); // unregisters; in-flight callbacks finish first
        _events.Writer.TryComplete();
        await _loop.WaitAsync(cancellationToken);
        _sink = null;
    }

    private void Post(UsbEventKind kind, string path, IPodTransport? transport = null) =>
        _events.Writer.TryWrite(new UsbEvent(kind, path, null, transport));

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
                    case UsbEventKind.Released:
                        OnReleased(e.Path, e.Transport!);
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
        catch (Exception ex) when (UsbOpenFailure.IsInUse(ex))
        {
            // docs/service/03-macro-architecture.md §3.2: WinUSB is exclusive, so a device another process holds cannot be opened — not a fault of the device,
            // and nothing to retry until the holder lets go. No notification announces that, so it stays refused until
            // a re-enumerate or a replug.
            diagnostics.DeviceRejected(path, RejectionCategory.InUse, UsbOpenFailure.InUseReason);
            logger.LogWarning("USB device {Path} is in use by another process. {Hint}", path, UsbOpenFailure.InUseHint);
            return;
        }
        catch (Exception ex)
        {
            diagnostics.DeviceRejected(path, RejectionCategory.OpenFailed, ex.Message);
            logger.LogWarning(ex, "Could not open USB device {Path}", path);
            return;
        }

        var identity = device.Identity;
        if (!PodIdentityPolicy.IsAurisPod(in identity, out var rejection))
        {
            // docs/service/09-debug-bridge.md §9: a device that is not an Auris Pod is never surfaced as a Pod — no registry entry, no event. docs/service/21-pipe-surface-audit.md §21 keeps
            // the refusal itself readable, which is the difference between "nothing happened" and a diagnosable answer.
            diagnostics.DeviceRejected(path, RejectionCategory.NotAPod, rejection ?? "not an Auris Pod");
            logger.LogDebug("Ignoring USB device {Path}: {Reason}", path, rejection);
            device.Dispose();
            return;
        }

        IPodTransport transport;
        try
        {
            var inner = device.CreateTransport(options.Value.Pod.HandshakeTimeout, lifecycle => OnLifecycle(path, lifecycle));
            transport = new ReleasingTransport(inner, released => Post(UsbEventKind.Released, path, released));
        }
        catch (Exception ex)
        {
            diagnostics.DeviceRejected(path, RejectionCategory.NoControlChannel, ex.Message);
            logger.LogWarning(ex, "Auris Pod {Serial} at {Path} has no usable control channel", identity.Serial, path);
            device.Dispose();
            return;
        }

        diagnostics.DeviceAccepted(path); // it works now; an earlier refusal for this path is history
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

    /// <summary>
    /// The service closed a transport this source handed out — <c>drop-pod</c> (docs/service/21-pipe-surface-audit.md §21), or the detach that follows any
    /// departure. The path is forgotten so a later re-enumerate opens it again: without this it stayed "attached" to a
    /// closed transport, re-enumerate skipped it, and only a physical replug brought the Pod back. Nothing is reported
    /// to the sink, which already let the Pod go. Matched by transport, so a stale release cannot drop a newer session
    /// on the same path; after an ordinary removal the path is no longer attached and this is a no-op.
    /// </summary>
    private void OnReleased(string path, IPodTransport transport)
    {
        if (_attached.TryGetValue(path, out var pod) && ReferenceEquals(pod.Transport, transport))
        {
            _attached.Remove(path);
            logger.LogInformation("USB Pod {Serial} released; a re-enumerate will open it again", pod.Serial);
        }
    }

    /// <summary>
    /// The PnP manager spoke about a handle we hold (docs/service/03-macro-architecture.md §3.2). Everything here is a *post*: the answer Windows was waiting
    /// for was already given, synchronously, by closing the handle before this ran. What is left is to let the rest of
    /// the service catch up, which is the same queue an ordinary arrival or removal goes through — so a lifecycle event
    /// and an interface notification for the same path can never overtake one another.
    /// </summary>
    private void OnLifecycle(string path, UsbDeviceLifecycle lifecycle)
    {
        switch (lifecycle)
        {
            case UsbDeviceLifecycle.QueryRemove:
            case UsbDeviceLifecycle.RemovePending:
                // Treated as a departure even though the device may still be physically present: our handle is gone, so
                // the Pod is unreachable, which is exactly what "departed" means here. A real unplug follows with an
                // interface removal for the same path, which finds nothing attached and is a no-op.
                Post(UsbEventKind.Removed, path);
                break;

            case UsbDeviceLifecycle.QueryRemoveFailed:
                // Someone else vetoed after we had already let go. The interface never went away, so no arrival will
                // ever be reported for it — without this the Pod would stay dead until it was physically replugged.
                logger.LogInformation("Removal of the Pod at {Path} was cancelled; reopening", path);
                Post(UsbEventKind.Arrived, path);
                break;
        }
    }

    private enum UsbEventKind
    {
        Arrived,
        Removed,
        Released,
        Marker,
    }

    private readonly record struct UsbEvent(UsbEventKind Kind, string Path, TaskCompletionSource? Marker, IPodTransport? Transport);

    /// <summary>
    /// The transport handed to the sink: the device's own, plus a report back to this source once it is disposed, so
    /// the source learns the service let go of a device that never left (<see cref="OnReleased"/>).
    /// </summary>
    private sealed class ReleasingTransport(IPodTransport inner, Action<IPodTransport> onReleased) : IPodTransport
    {
        private int _disposed;

        public TimeSpan HandshakeTimeout => inner.HandshakeTimeout;

        public ValueTask<int> ReadFrameAsync(Memory<byte> buffer, CancellationToken cancellationToken) =>
            inner.ReadFrameAsync(buffer, cancellationToken);

        public ValueTask WriteFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) =>
            inner.WriteFrameAsync(frame, cancellationToken);

        public bool HasDataChannel => inner.HasDataChannel;

        public ValueTask<int> ReadDataAsync(Memory<byte> buffer, CancellationToken cancellationToken) =>
            inner.ReadDataAsync(buffer, cancellationToken);

        public ValueTask WriteDataAsync(ReadOnlyMemory<byte> packet, CancellationToken cancellationToken) =>
            inner.WriteDataAsync(packet, cancellationToken);

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            await inner.DisposeAsync();
            onReleased(this);
        }
    }
}
