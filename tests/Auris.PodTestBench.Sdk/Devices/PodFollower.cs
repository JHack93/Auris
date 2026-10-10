using System.Text.Json.Nodes;
using Auris.PodTestBench.Tracing;
using Auris.PodTestBench.Transport;

namespace Auris.PodTestBench.Devices;

/// <summary>
/// Keeps the bench on one Pod across everything it goes through: whenever the followed Pod is running and the bench
/// has no transport, it is opened and attached — after a replug, a re-enable, a return from the loader. A Pod held by
/// another process is reported on its device record, never retried in a loop: <c>open</c> tries again.
/// </summary>
public sealed class PodFollower : IDisposable
{
    private readonly PodBench _bench;
    private readonly DeviceWatcher _watcher;
    private readonly SemaphoreSlim _opening = new(1, 1);

    public PodFollower(PodBench bench, DeviceWatcher watcher, string? serial)
    {
        _bench = bench;
        _watcher = watcher;
        Serial = serial?.ToUpperInvariant();
        _watcher.Changed += OnChanged;
        bench.AddStateSection("follow", () => new JsonObject { ["serial"] = Serial ?? "any", ["auto"] = AutoOpen });
    }

    /// <summary>The Pod followed; null follows whichever single Pod there is.</summary>
    public string? Serial { get; set; }

    /// <summary>Whether a running Pod is opened by itself. On by default.</summary>
    public bool AutoOpen { get; set; } = true;

    /// <summary>Opens the followed Pod (or <paramref name="serial"/>) now, whatever <see cref="AutoOpen"/> says.</summary>
    public async Task OpenAsync(string? serial = null, CancellationToken cancellationToken = default)
    {
        var target = serial?.ToUpperInvariant() ?? Serial;
        var running = _watcher.Devices.Where(d => d.Presence == PodPresence.Running && (target is null || d.Serial == target)).ToList();
        var device = running.Count switch
        {
            1 => running[0],
            0 => throw new BenchException(target is null
                ? "no Pod is running on USB"
                : $"Pod {target} is not running: {(_watcher.Find(target)?.Presence.ToString() ?? "never seen")}"),
            _ => throw new BenchException($"{running.Count} Pods are running ({string.Join(", ", running.Select(d => d.Serial))}); name one"),
        };

        await OpenDeviceAsync(device, cancellationToken);
    }

    private void OnChanged(DeviceRecord device)
    {
        if (AutoOpen && device.Presence == PodPresence.Running && device.Held is null && _bench.Transport is null
            && (Serial is null || device.Serial == Serial))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await OpenDeviceAsync(device, CancellationToken.None);
                }
                catch (BenchException ex)
                {
                    _bench.Trace.Write(TraceLayer.Device, "open", $"{device.Serial}: {ex.Message}");
                }
            });
        }
    }

    private async Task OpenDeviceAsync(DeviceRecord device, CancellationToken cancellationToken)
    {
        await _opening.WaitAsync(cancellationToken);
        try
        {
            if (_bench.Transport is { } open && string.Equals(open.Identity.Serial, device.Serial, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            IBenchTransport transport;
            try
            {
                transport = WinUsbTransport.Open(device.PodPath ?? throw new BenchException($"Pod {device.Serial} has no interface to open"));
            }
            catch (PodHeldException ex)
            {
                var reason = $"{ex.Message}; {DeviceWatcher.LikelyHolders()}";
                _watcher.NoteHeld(device.Serial, reason);
                throw new PodHeldException(reason);
            }

            _watcher.NoteHeld(device.Serial, null);
            await _bench.AttachAsync(transport);
        }
        finally
        {
            _opening.Release();
        }
    }

    public void Dispose() => _watcher.Changed -= OnChanged;
}
