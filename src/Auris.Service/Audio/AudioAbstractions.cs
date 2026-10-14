using Auris.Contracts.Pipe;

namespace Auris.Service.Audio;

/// <summary>Volume is the Core Audio master scalar (0.0..1.0).</summary>
public readonly record struct AudioState(float Volume, bool Muted);

/// <summary>
/// One endpoint change notification. <see cref="EventContext"/> is the Core Audio event-context GUID of the write that
/// caused it (<see cref="Guid.Empty"/> for writers that pass none) — how an AurisPair tells its own Pod's echo from a
/// foreign change (docs/service/03-macro-architecture.md §3.6).
/// </summary>
public readonly record struct AudioChange(AudioState State, Guid EventContext);

/// <summary>
/// Where an endpoint sits inside its device (docs/service/17-audio-endpoint-identity.md §17.1): the kernel-streaming filter it belongs to, named by the reference
/// string of the filter interface (<c>\waveout2</c>, <c>\global</c>), and the local ID of the filter pin it is wired to.
/// Defined by the driver, so it tells sibling endpoints apart regardless of names, ports or reboots.
/// </summary>
public readonly record struct AudioEndpointSlot(string FilterReference, uint PinId)
{
    /// <summary>The reference string is what follows the interface class GUID of a filter interface path.</summary>
    public static AudioEndpointSlot FromFilterInterface(string filterInterface, uint pinId)
    {
        var classEnd = filterInterface.LastIndexOf('}');
        return new AudioEndpointSlot(filterInterface[(classEnd + 1)..].ToLowerInvariant(), pinId);
    }

    public override string ToString() => $"{FilterReference}#{PinId}";

    public static bool TryParse(string? text, out AudioEndpointSlot slot)
    {
        slot = default;
        var separator = text?.LastIndexOf('#') ?? -1;
        if (separator < 0 || !uint.TryParse(text.AsSpan(separator + 1), out var pin))
        {
            return false;
        }

        slot = new AudioEndpointSlot(text![..separator], pin);
        return true;
    }
}

/// <summary>
/// What a discovery source reports about one present endpoint (docs/service/03-macro-architecture.md §3.3): the raw, session-scoped Core Audio ID plus the raw
/// metadata Device Registry resolves identity from (docs/service/17-audio-endpoint-identity.md §17). The source never interprets the metadata.
/// </summary>
/// <param name="FriendlyName">Windows' composed display name, e.g. "Headset G635 (Logitech G635/G633s Gaming Headset)".</param>
/// <param name="HardwareInstanceId">Device instance ID of the hardware node behind the endpoint (e.g.
/// <c>USB\VID_046D&amp;PID_0893\F2A37825</c>), whatever its trailing segment looks like; null when not resolvable.</param>
/// <param name="ContainerId">Raw <c>PKEY_Device_ContainerId</c>, sentinel values included; null when not readable.</param>
/// <param name="EndpointName">The user-editable half of the name (<c>PKEY_Device_DeviceDesc</c>, "Headset G635").</param>
/// <param name="AdapterName">The product half (<c>PKEY_DeviceInterface_FriendlyName</c>, "Logitech G635/G633s Gaming Headset").</param>
/// <param name="FormFactor">Raw <c>PKEY_AudioEndpoint_FormFactor</c> (<c>EndpointFormFactor</c>: speakers, headphones, S/PDIF, …).</param>
public sealed record AudioEndpointInfo(
    string EndpointId,
    string FriendlyName,
    AudioFlow Flow,
    string? HardwareInstanceId = null,
    Guid? ContainerId = null,
    string? EndpointName = null,
    string? AdapterName = null,
    AudioEndpointSlot? Slot = null,
    uint? FormFactor = null);

/// <summary>
/// An opened endpoint can no longer be used — removed, disabled, or failing (e.g. <c>AUDCLNT_E_DEVICE_INVALIDATED</c>).
/// Unlike a malformed Pod frame (docs/service/10-security.md §10.4), an endpoint has no "connected but confused" state to land in.
/// </summary>
public sealed class AudioEndpointUnavailableException(string endpointId, Exception? innerException = null)
    : Exception($"Audio endpoint {endpointId} is not available.", innerException)
{
    public string EndpointId { get; } = endpointId;
}

/// <summary>
/// One opened audio endpoint (<c>IAudioEndpointVolume</c>, docs/service/03-macro-architecture.md §3.5). Every member other than <see cref="IDisposable.Dispose"/>
/// throws <see cref="AudioEndpointUnavailableException"/> when the endpoint cannot be used any more.
/// Calls are synchronous: Core Audio answers these over local RPC well within a hot-path budget (docs/service/04-concurrency.md §4.2; measured by the
/// Core Audio smoke tests).
/// </summary>
public interface IAudioEndpointControl : IDisposable
{
    string EndpointId { get; }

    AudioState GetState();

    void SetVolume(float volume, Guid eventContext);

    void SetMute(bool muted, Guid eventContext);

    /// <summary>
    /// Per-endpoint change notification (<c>RegisterControlChangeNotify</c>, docs/service/03-macro-architecture.md §3.5). The callback may run on any
    /// thread and must not block. Disposing the returned handle unregisters.
    /// </summary>
    IDisposable Subscribe(Action<AudioChange> onChanged);
}

public interface IAudioEndpointProvider
{
    /// <summary>Opens a present endpoint by its raw ID. Returns false when this provider cannot open it.</summary>
    bool TryOpen(string endpointId, out IAudioEndpointControl? control);

    /// <summary>
    /// An opened endpoint failed. The provider re-verifies it and, if it is really gone, reports the departure through
    /// discovery like any other; an endpoint still present is left alone (nothing would ever re-announce it otherwise).
    /// Endpoints the provider does not know are ignored.
    /// </summary>
    void ReportUnavailable(string endpointId);
}

public interface IAudioDiscoverySink
{
    /// <summary>
    /// Also raised again for an endpoint already reported, whenever any of its metadata changed — a rename in Windows
    /// Sound settings included (docs/service/03-macro-architecture.md §3.3, docs/service/17-audio-endpoint-identity.md §17.4). Receivers treat it as an idempotent upsert.
    /// </summary>
    void OnEndpointArrived(AudioEndpointInfo endpoint);

    void OnEndpointDeparted(string endpointId);

    /// <summary>As <see cref="Pods.IPodDiscoverySink.OnSourceFailed"/>, for an audio discovery source.</summary>
    void OnSourceFailed(string source, string error);
}

/// <summary>System-wide endpoint presence only (<c>IMMNotificationClient</c>, docs/service/03-macro-architecture.md §3.3) — never volume/mute changes.</summary>
public interface IAudioDiscoverySource
{
    string Name { get; }

    /// <summary>Registers for live notifications first, then reports already-present endpoints (docs/service/07-startup.md §7 step 2).</summary>
    Task StartAsync(IAudioDiscoverySink sink, CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken);

    /// <summary>Whether this source can repeat its enumeration on demand (docs/service/21-pipe-surface-audit.md §21).</summary>
    bool CanReenumerate => false;

    /// <summary>
    /// Re-runs the docs/service/07-startup.md §7 step 2 enumeration against the sink registered at start. Arrivals are idempotent upserts, so this
    /// only changes anything for an endpoint the service does not already know — which is exactly the case a missed
    /// notification leaves behind, and today the only cure for it is restarting the service.
    /// </summary>
    Task ReenumerateAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Routes an open to whichever registered backend knows the endpoint (real Core Audio, simulation, or both).</summary>
public sealed class CompositeAudioEndpointProvider(IEnumerable<IAudioEndpointProvider> providers)
{
    private readonly IAudioEndpointProvider[] _providers = [.. providers];

    public bool TryOpen(string endpointId, out IAudioEndpointControl? control)
    {
        foreach (var provider in _providers)
        {
            if (provider.TryOpen(endpointId, out control) && control is not null)
            {
                return true;
            }
        }

        control = null;
        return false;
    }

    public void ReportUnavailable(string endpointId)
    {
        foreach (var provider in _providers)
        {
            provider.ReportUnavailable(endpointId);
        }
    }
}
