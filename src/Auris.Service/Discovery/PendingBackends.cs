using Auris.Service.Audio;
using Auris.Service.Pods;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Discovery;

/// <summary>
/// Placeholder for the real USB Watcher backend (src/Auris.Service/CLAUDE.md §3.2): <c>CM_Register_Notification</c>
/// for device-interface arrival/removal, then opening WinUSB and building a <c>WinUsbPodTransport</c> bound to the
/// thread pool (§4.2). Registered when simulation is disabled so the composition is already in its final shape.
/// </summary>
public sealed class UsbPodDiscovery(ILogger<UsbPodDiscovery> logger) : IPodDiscoverySource
{
    public string Name => "winusb";

    public Task StartAsync(IPodDiscoverySink sink, CancellationToken cancellationToken)
    {
        logger.LogWarning("WinUSB Pod discovery is not implemented yet; no physical Pods will be detected");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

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
