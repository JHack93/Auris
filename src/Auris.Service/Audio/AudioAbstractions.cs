using Auris.Contracts.Pipe;

namespace Auris.Service.Audio;

/// <summary>Volume is the Core Audio master scalar (0.0..1.0).</summary>
public readonly record struct AudioState(float Volume, bool Muted);

public sealed record AudioEndpointInfo(string EndpointId, string FriendlyName, AudioFlow Flow);

/// <summary>
/// One opened audio endpoint (future real implementation: <c>IAudioEndpointVolume</c> via CsWin32).
/// Get/Set are synchronous: Core Audio calls are in-process and fast.
/// </summary>
public interface IAudioEndpointControl : IDisposable
{
    string EndpointId { get; }

    AudioState GetState();

    void SetVolume(float volume);

    void SetMute(bool muted);

    /// <summary>
    /// Per-endpoint change notification (<c>RegisterControlChangeNotify</c>, §3.5). The callback may run on any
    /// thread and must not block. Disposing the returned handle unregisters.
    /// </summary>
    IDisposable Subscribe(Action<AudioState> onChanged);
}

public interface IAudioEndpointProvider
{
    /// <summary>Opens a present endpoint. Returns false when the endpoint is not currently available.</summary>
    bool TryOpen(string endpointId, out IAudioEndpointControl? control);
}

public interface IAudioDiscoverySink
{
    void OnEndpointArrived(AudioEndpointInfo endpoint);

    void OnEndpointDeparted(string endpointId);
}

/// <summary>System-wide endpoint presence only (<c>IMMNotificationClient</c>, §3.3) — never volume/mute changes.</summary>
public interface IAudioDiscoverySource
{
    string Name { get; }

    /// <summary>Registers for live notifications first, then reports already-present endpoints (§7 step 2).</summary>
    Task StartAsync(IAudioDiscoverySink sink, CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken);
}
