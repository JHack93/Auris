using Microsoft.Extensions.Logging;

namespace Auris.Service.Audio;

public interface IAudioStateObserver
{
    void OnAudioStateChanged(AudioState state);
}

/// <summary>
/// Manipulation of, and live subscription to, one paired audio endpoint (src/Auris.Service/CLAUDE.md §3.5).
/// The subscription is active only while its AurisPair is fully operational (§6.4). Used exclusively from
/// its AurisPair's mailbox loop, so it carries no synchronization of its own.
/// </summary>
public sealed class AudioLink : IDisposable
{
    private readonly IAudioEndpointProvider _provider;
    private readonly ILogger _logger;
    private IAudioEndpointControl? _control;
    private IDisposable? _subscription;

    public AudioLink(string endpointId, IAudioEndpointProvider provider, ILogger logger)
    {
        EndpointId = endpointId;
        _provider = provider;
        _logger = logger;
    }

    public string EndpointId { get; }

    public bool IsActive => _control is not null;

    public bool TryActivate(IAudioStateObserver observer)
    {
        if (_control is not null)
        {
            return true;
        }

        if (!_provider.TryOpen(EndpointId, out var control) || control is null)
        {
            _logger.LogWarning("Audio endpoint {EndpointId} could not be opened", EndpointId);
            return false;
        }

        _control = control;
        _subscription = control.Subscribe(observer.OnAudioStateChanged);
        _logger.LogDebug("Audio endpoint {EndpointId} subscription active", EndpointId);
        return true;
    }

    public void Deactivate()
    {
        _subscription?.Dispose();
        _subscription = null;
        _control?.Dispose();
        _control = null;
    }

    /// <summary>Live read of the real, settled endpoint value.</summary>
    public AudioState ReadState() => Control.GetState();

    public void SetVolume(float volume) => Control.SetVolume(Math.Clamp(volume, 0f, 1f));

    public void SetMute(bool muted) => Control.SetMute(muted);

    public void Dispose() => Deactivate();

    private IAudioEndpointControl Control =>
        _control ?? throw new InvalidOperationException($"Audio endpoint {EndpointId} is not active.");
}
