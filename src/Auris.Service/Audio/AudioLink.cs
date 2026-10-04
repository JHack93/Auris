using Microsoft.Extensions.Logging;

namespace Auris.Service.Audio;

public interface IAudioStateObserver
{
    void OnAudioStateChanged(AudioChange change);
}

/// <summary>
/// Manipulation of, and live subscription to, one paired audio endpoint (docs/service/03-macro-architecture.md §3.5). Identified by
/// the Service-generated audio ID (docs/service/17-audio-endpoint-identity.md §17.1); the raw Core Audio endpoint it currently resolves to is supplied at each
/// activation, since it can change across reconnects. The subscription is active only while its AurisPair is fully
/// operational (docs/service/06-entity-lifecycle.md §6.4). Used exclusively from its AurisPair's mailbox loop, so it carries no synchronization of its own.
/// </summary>
public sealed class AudioLink : IDisposable
{
    private readonly CompositeAudioEndpointProvider _provider;
    private readonly ILogger _logger;
    private IAudioEndpointControl? _control;
    private IDisposable? _subscription;

    public AudioLink(Guid audioId, CompositeAudioEndpointProvider provider, ILogger logger)
    {
        AudioId = audioId;
        _provider = provider;
        _logger = logger;
    }

    public Guid AudioId { get; }

    /// <summary>The raw endpoint currently open, if any.</summary>
    public string? EndpointId => _control?.EndpointId;

    public bool IsActive => _control is not null;

    public bool TryActivate(string endpointId, IAudioStateObserver observer)
    {
        if (_control is not null)
        {
            if (string.Equals(_control.EndpointId, endpointId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            Deactivate(); // the audio entity now resolves to a different physical endpoint
        }

        if (!_provider.TryOpen(endpointId, out var control) || control is null)
        {
            _logger.LogWarning("Audio endpoint {EndpointId} ({AudioId}) could not be opened", endpointId, AudioId);
            _provider.ReportUnavailable(endpointId);
            return false;
        }

        try
        {
            _subscription = control.Subscribe(observer.OnAudioStateChanged);
        }
        catch (AudioEndpointUnavailableException ex)
        {
            _logger.LogWarning(ex, "Audio endpoint {EndpointId} ({AudioId}) refused a change subscription", endpointId, AudioId);
            control.Dispose();
            _provider.ReportUnavailable(endpointId);
            return false;
        }

        _control = control;
        _logger.LogDebug("Audio endpoint {EndpointId} ({AudioId}) subscription active", endpointId, AudioId);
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
    public AudioState ReadState()
    {
        var control = Control;
        try
        {
            return control.GetState();
        }
        catch (AudioEndpointUnavailableException)
        {
            OnFault(control);
            throw;
        }
    }

    /// <summary>Returns the event context the write was tagged with (docs/service/03-macro-architecture.md §3.14 plumbing).</summary>
    public Guid SetVolume(float volume)
    {
        var control = Control;
        var eventContext = Guid.NewGuid();
        try
        {
            control.SetVolume(Math.Clamp(volume, 0f, 1f), eventContext);
        }
        catch (AudioEndpointUnavailableException)
        {
            OnFault(control);
            throw;
        }

        return eventContext;
    }

    /// <summary>Returns the event context the write was tagged with (docs/service/03-macro-architecture.md §3.14 plumbing).</summary>
    public Guid SetMute(bool muted)
    {
        var control = Control;
        var eventContext = Guid.NewGuid();
        try
        {
            control.SetMute(muted, eventContext);
        }
        catch (AudioEndpointUnavailableException)
        {
            OnFault(control);
            throw;
        }

        return eventContext;
    }

    public void Dispose() => Deactivate();

    /// <summary>The endpoint behaves as departed for this link at once; discovery confirms whether it really is gone.</summary>
    private void OnFault(IAudioEndpointControl control)
    {
        var endpointId = control.EndpointId;
        _logger.LogWarning("Audio endpoint {EndpointId} ({AudioId}) failed; deactivating", endpointId, AudioId);
        Deactivate();
        _provider.ReportUnavailable(endpointId);
    }

    private IAudioEndpointControl Control =>
        _control ?? throw new InvalidOperationException($"Audio {AudioId} is not active.");
}
