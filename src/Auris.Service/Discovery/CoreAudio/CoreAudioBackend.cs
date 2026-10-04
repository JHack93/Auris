using System.Threading.Channels;
using Auris.Service.Audio;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Discovery.CoreAudio;

/// <summary>
/// Receives <c>IMMNotificationClient</c> callbacks. They run on an arbitrary RPC thread and must not block, wait, or call
/// back into the MMDevice API — implementations only enqueue.
/// </summary>
public interface ICoreAudioNotificationHandler
{
    void OnDeviceAdded(string endpointId);

    void OnDeviceRemoved(string endpointId);

    void OnDeviceStateChanged(string endpointId, bool active);

    /// <summary>Raised only for the name properties (<c>PKEY_Device_FriendlyName</c>, <c>PKEY_Device_DeviceDesc</c>); others are filtered natively.</summary>
    void OnNameChanged(string endpointId);
}

/// <summary>
/// The native seam of the Core Audio backend (MMDevice API + Configuration Manager), so the logic in
/// <see cref="CoreAudioBackend"/> is testable without audio hardware. All members are callable from any thread.
/// </summary>
public interface ICoreAudioSystem : IDisposable
{
    /// <summary>Registers the endpoint notification callback. Called once, before the first enumeration (docs/service/07-startup.md §7 step 2).</summary>
    void Start(ICoreAudioNotificationHandler handler);

    /// <summary>Raw IDs of every endpoint currently in <c>DEVICE_STATE_ACTIVE</c>, render and capture alike.</summary>
    IReadOnlyList<string> EnumerateActiveEndpointIds();

    /// <summary>Current metadata of an endpoint, or null when it does not exist or is not active.</summary>
    AudioEndpointInfo? TryDescribeActive(string endpointId);

    /// <summary>Opens <c>IAudioEndpointVolume</c>. Throws <see cref="AudioEndpointUnavailableException"/> when it cannot.</summary>
    IAudioEndpointControl Open(string endpointId);
}

/// <summary>
/// The real Audio Watcher backend (docs/service/03-macro-architecture.md §3.3) and endpoint provider (§3.5). Plain logic over
/// <see cref="ICoreAudioSystem"/>: native callbacks only enqueue, and one loop turns them into discovery events, so an
/// enumeration snapshot and a live notification for the same endpoint merge, and events for one endpoint keep their
/// order. Only <c>DEVICE_STATE_ACTIVE</c> endpoints are ever reported; departure is reported only for an endpoint
/// previously reported as arrived, and a re-report only when something about it actually changed.
/// </summary>
public sealed class CoreAudioBackend(ICoreAudioSystem system, ILogger<CoreAudioBackend> logger)
    : IAudioDiscoverySource, IAudioEndpointProvider, ICoreAudioNotificationHandler
{
    private readonly Channel<CoreAudioEvent> _events = Channel.CreateUnbounded<CoreAudioEvent>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<string, AudioEndpointInfo> _reported = new(StringComparer.OrdinalIgnoreCase); // loop-owned
    private Task _loop = Task.CompletedTask;
    private IAudioDiscoverySink? _sink;

    public string Name => "core-audio";

    public async Task StartAsync(IAudioDiscoverySink sink, CancellationToken cancellationToken)
    {
        _sink = sink;
        _loop = Task.Run(ProcessAsync, CancellationToken.None);

        system.Start(this); // live registration first, then the snapshot (docs/service/07-startup.md §7 step 2)
        _events.Writer.TryWrite(new CoreAudioEvent(CoreAudioEventKind.Enumerate, ""));

        // "Enumeration reported" means processed, not merely queued (docs/service/07-startup.md §7 step 3 reconciles right after).
        var enumerated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _events.Writer.TryWrite(new CoreAudioEvent(CoreAudioEventKind.Marker, "", enumerated));
        await enumerated.Task.WaitAsync(cancellationToken);
    }

    public bool CanReenumerate => true;

    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21: re-reads the active endpoint set and reports anything new or changed. A re-report only reaches the sink when
    /// something about the endpoint actually differs from what was last reported, so a healthy backend re-enumerates to
    /// no effect — and one that missed an <c>IMMNotificationClient</c> callback catches up without a service restart.
    /// </summary>
    public async Task ReenumerateAsync(CancellationToken cancellationToken)
    {
        _events.Writer.TryWrite(new CoreAudioEvent(CoreAudioEventKind.Enumerate, ""));

        var enumerated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _events.Writer.TryWrite(new CoreAudioEvent(CoreAudioEventKind.Marker, "", enumerated));
        await enumerated.Task.WaitAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        system.Dispose(); // unregisters the notification callback
        _events.Writer.TryComplete();
        await _loop.WaitAsync(cancellationToken);
        _sink = null;
    }

    public bool TryOpen(string endpointId, out IAudioEndpointControl? control)
    {
        try
        {
            control = system.Open(endpointId);
            return true;
        }
        catch (AudioEndpointUnavailableException ex)
        {
            logger.LogDebug(ex, "Core Audio could not open endpoint {EndpointId}", endpointId);
            control = null;
            return false;
        }
    }

    public void ReportUnavailable(string endpointId) => Post(CoreAudioEventKind.Refresh, endpointId);

    void ICoreAudioNotificationHandler.OnDeviceAdded(string endpointId) => Post(CoreAudioEventKind.Refresh, endpointId);

    void ICoreAudioNotificationHandler.OnDeviceRemoved(string endpointId) => Post(CoreAudioEventKind.Removed, endpointId);

    void ICoreAudioNotificationHandler.OnDeviceStateChanged(string endpointId, bool active) =>
        Post(active ? CoreAudioEventKind.Refresh : CoreAudioEventKind.Removed, endpointId);

    void ICoreAudioNotificationHandler.OnNameChanged(string endpointId) => Post(CoreAudioEventKind.Refresh, endpointId);

    private void Post(CoreAudioEventKind kind, string endpointId) => _events.Writer.TryWrite(new CoreAudioEvent(kind, endpointId));

    private async Task ProcessAsync()
    {
        await foreach (var e in _events.Reader.ReadAllAsync())
        {
            try
            {
                switch (e.Kind)
                {
                    case CoreAudioEventKind.Enumerate:
                        foreach (var endpointId in system.EnumerateActiveEndpointIds())
                        {
                            Refresh(endpointId);
                        }

                        break;
                    case CoreAudioEventKind.Refresh:
                        Refresh(e.EndpointId);
                        break;
                    case CoreAudioEventKind.Removed:
                        Depart(e.EndpointId);
                        break;
                    case CoreAudioEventKind.Marker:
                        e.Marker!.TrySetResult();
                        break;
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Core Audio discovery failed handling {Kind} for {EndpointId}", e.Kind, e.EndpointId);
                e.Marker?.TrySetResult();
            }
        }
    }

    /// <summary>Re-reads one endpoint and reports whatever changed since it was last reported: arrival, departure, rename.</summary>
    private void Refresh(string endpointId)
    {
        AudioEndpointInfo? current;
        try
        {
            current = system.TryDescribeActive(endpointId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not describe audio endpoint {EndpointId}; treating it as not active", endpointId);
            current = null;
        }

        if (current is null)
        {
            Depart(endpointId);
            return;
        }

        if (!_reported.TryGetValue(endpointId, out var previous))
        {
            _reported[endpointId] = current;
            logger.LogInformation("Audio endpoint {EndpointId} ({FriendlyName}, {Flow}) present", endpointId, current.FriendlyName, current.Flow);
            _sink?.OnEndpointArrived(current);
            return;
        }

        if (current == previous)
        {
            return; // a duplicate notification, or a failure report for an endpoint that is still fine
        }

        _reported[endpointId] = current;
        logger.LogInformation("Audio endpoint {EndpointId} changed: {FriendlyName}", endpointId, current.FriendlyName);
        _sink?.OnEndpointArrived(current); // a rename or other metadata change: an idempotent re-report refreshes the entity
    }

    private void Depart(string endpointId)
    {
        if (_reported.Remove(endpointId))
        {
            logger.LogInformation("Audio endpoint {EndpointId} no longer present", endpointId);
            _sink?.OnEndpointDeparted(endpointId);
        }
    }

    private enum CoreAudioEventKind
    {
        Enumerate,
        Refresh,
        Removed,
        Marker,
    }

    private readonly record struct CoreAudioEvent(CoreAudioEventKind Kind, string EndpointId, TaskCompletionSource? Marker = null);
}
