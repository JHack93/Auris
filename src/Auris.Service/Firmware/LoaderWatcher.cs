using System.Runtime.Versioning;
using Auris.Service.Discovery.Usb;
using Auris.Service.Orchestration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Firmware;

/// <summary>
/// Reports boot ROM loaders arriving and leaving (docs/service/23-pod-firmware-update.md §23.2), event-driven through the same
/// Configuration Manager notifications that watch Pods (docs/service/03-macro-architecture.md §3.2) — no polling. It only reads a loader's serial from its
/// device instance IDs and never opens it: deciding whether a loader belongs to a known Pod, and touching it at all, is
/// the Orchestrator's (docs/service/23-pod-firmware-update.md §23.4). A loader whose serial cannot be read is not an RP2350 loader and is ignored.
/// </summary>
[SupportedOSPlatform("windows8.0")]
internal sealed class LoaderWatcher(IOrchestratorInbox inbox, ILogger<LoaderWatcher> logger) : IHostedService, IDisposable
{
    private readonly CmDeviceInterfaceMonitor _monitor = new();

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _monitor.Start(LoaderSerial.InterfaceGuid, OnArrived, path => inbox.Post(new LoaderDeparted(path)));
            foreach (var path in _monitor.EnumeratePresent(LoaderSerial.InterfaceGuid))
            {
                OnArrived(path);
            }
        }
        catch (InvalidOperationException ex)
        {
            // Best effort, like every discovery source: without it, updates can still be started, but a loader is never seen.
            logger.LogError(ex, "Watching for Pod loaders failed; firmware updates will not find a Pod in its loader");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _monitor.Dispose(); // unregisters; in-flight callbacks finish first
        return Task.CompletedTask;
    }

    public void Dispose() => _monitor.Dispose();

    /// <summary>Called from a PnP callback on an arbitrary thread: it only reads two properties and posts.</summary>
    private void OnArrived(string path)
    {
        var serial = LoaderDeviceResolver.ResolveSerial(path, out var composite, out var deviceId);
        if (serial is null)
        {
            // docs/root/05-interoperability.md §5.8: only the RP2350 boot ROM (2E8A:000F) is ever a candidate. Logged with its ID, so a board
            // that never shows up in Pod setup can be diagnosed.
            logger.LogInformation("Ignoring loader {DeviceId}: not an RP2350 boot ROM loader (2E8A:000F) with a serial", deviceId ?? path);
            return;
        }

        logger.LogInformation("Boot ROM loader {Serial} appeared{Drive}", serial, composite ? " (with its drive)" : "");
        inbox.Post(new LoaderArrived(serial, path, composite));
    }
}

/// <summary>The native <see cref="ILoaderOpener"/>.</summary>
[SupportedOSPlatform("windows8.0")]
internal sealed class PicobootLoaderOpener : ILoaderOpener
{
    public async Task<IPicoboot> OpenAsync(string devicePath, CancellationToken cancellationToken) =>
        await PicobootDevice.OpenAsync(devicePath, cancellationToken);
}

/// <summary>Where no USB backend runs (tests, simulation): an update that reaches a loader fails plainly.</summary>
internal sealed class UnavailableLoaderOpener : ILoaderOpener
{
    public Task<IPicoboot> OpenAsync(string devicePath, CancellationToken cancellationToken) =>
        throw new IOException("This Auris Service has no USB backend, so it cannot reach a Pod's loader.");
}
