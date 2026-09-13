using Auris.Service.Audio;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Discovery;

/// <summary>
/// Placeholder for the real Audio Watcher backend (§3.3, §3.5): <c>IMMNotificationClient</c> for presence and
/// <c>IAudioEndpointVolume</c> + <c>RegisterControlChangeNotify</c> per opened endpoint, via CsWin32.
/// </summary>
public sealed class CoreAudioBackend(ILogger<CoreAudioBackend> logger) : IAudioDiscoverySource, IAudioEndpointProvider
{
    public string Name => "core-audio";

    public Task StartAsync(IAudioDiscoverySink sink, CancellationToken cancellationToken)
    {
        logger.LogWarning("Core Audio discovery is not implemented yet; no audio endpoints will be detected");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public bool TryOpen(string endpointId, out IAudioEndpointControl? control)
    {
        control = null;
        return false;
    }
}
