using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Auris.Contracts.Protocol;
using Auris.PodTestBench.Tracing;
using Auris.PodTestBench.Transport;

namespace Auris.PodTestBench.Devices;

/// <summary>Where a Pod is, as Windows sees it.</summary>
public enum PodPresence
{
    /// <summary>Not on the bus: unplugged, or never seen.</summary>
    Absent,

    /// <summary>Running Auris firmware: its device interface is present.</summary>
    Running,

    /// <summary>Present but disabled in Device Manager: the bus is suspended and no interface is published (docs/pod/02-usb-transport.md §2.7).</summary>
    Disabled,

    /// <summary>In the boot ROM's loader, <c>VID_2E8A&amp;PID_000F</c> with the Pod's own serial (docs/pod/10-firmware-update.md §10.2).</summary>
    InLoader,
}

/// <summary>One Pod, by serial, across every state it passes through.</summary>
public sealed record DeviceRecord(
    string Serial,
    PodPresence Presence,
    string? PodPath,
    string? LoaderPath,
    bool LoaderDrive,
    string? Held,
    double SinceMs,
    int Transitions)
{
    public JsonObject ToJson() => new()
    {
        ["presence"] = Presence.ToString(),
        ["since"] = SinceMs,
        ["transitions"] = Transitions,
        ["podPath"] = PodPath,
        ["loaderPath"] = LoaderPath,
        ["loaderDrive"] = LoaderPath is null ? null : LoaderDrive,
        ["held"] = Held,
    };
}

/// <summary>
/// Every Auris Pod on this PC, followed by serial through every state a real Pod can be in: running, disabled, in its
/// loader (the boot ROM keeps the Pod's serial, so a Pod sent there by <c>EnterLoader</c> is the same record), absent;
/// and whether the PC is asleep. Arrivals and removals come from Configuration Manager notifications on the Pod's and
/// the loader's device interfaces; a removal is told apart from a disable by asking for the device node. Never opens
/// a device.
/// </summary>
public sealed class DeviceWatcher : IDisposable
{
    /// <summary>The device interface the RP2350 boot ROM's PICOBOOT interface declares (docs/service/23-pod-firmware-update.md §23.2).</summary>
    public static readonly Guid LoaderInterfaceGuid = new("bc7398c1-73cd-4cb7-98b8-913a8fca7bf6");

    private const string LoaderDevicePrefix = @"USB\VID_2E8A&PID_000F";

    private readonly BenchTrace _trace;
    private readonly PodBench? _bench;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DeviceRecord> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _serialByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Channel<(string Path, bool Arrived, bool Loader)> _events = Channel.CreateUnbounded<(string, bool, bool)>(new() { SingleReader = true });
    private readonly List<IDisposable> _monitors = [];
    private Task _loop = Task.CompletedTask;
    private bool _sleeping;
    private double? _lastSuspendMs;
    private double? _lastResumeMs;

    /// <param name="bench">When given, the watcher's part of the state (<c>devices</c>, <c>host</c>) joins the bench's document and its waits.</param>
    public DeviceWatcher(BenchTrace trace, PodBench? bench = null)
    {
        _trace = trace;
        _bench = bench;
        bench?.AddStateSection("devices", DevicesJson);
        bench?.AddStateSection("host", HostJson);
    }

    /// <summary>A record changed. Raised on the watcher's own thread, in event order.</summary>
    public event Action<DeviceRecord>? Changed;

    public IReadOnlyList<DeviceRecord> Devices
    {
        get { lock (_gate) { return _devices.Values.OrderBy(d => d.Serial).ToList(); } }
    }

    public bool HostSleeping
    {
        get { lock (_gate) { return _sleeping; } }
    }

    public DeviceRecord? Find(string serial)
    {
        lock (_gate)
        {
            return _devices.GetValueOrDefault(serial);
        }
    }

    /// <summary>Registers for notifications, then lists what is already present.</summary>
    public void Start()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(8))
        {
            throw new PlatformNotSupportedException("device notifications need Windows 8 or later");
        }

        // Registered before listing, so nothing arriving in between is missed; a duplicate arrival is harmless.
        _monitors.Add(new InterfaceMonitor(PodIdentityPolicy.DeviceInterfaceGuid, (path, arrived) => _events.Writer.TryWrite((path, arrived, false))));
        _monitors.Add(new InterfaceMonitor(LoaderInterfaceGuid, (path, arrived) => _events.Writer.TryWrite((path, arrived, true))));
        _monitors.Add(new PowerMonitor(OnPower));
        foreach (var path in DeviceInterfaces.Present(PodIdentityPolicy.DeviceInterfaceGuid))
        {
            _events.Writer.TryWrite((path, true, false));
        }

        foreach (var path in DeviceInterfaces.Present(LoaderInterfaceGuid))
        {
            _events.Writer.TryWrite((path, true, true));
        }

        _loop = Task.Run(ProcessAsync);
    }

    /// <summary>Records that opening the Pod failed because another process holds it, or (null) that it was opened.</summary>
    public void NoteHeld(string serial, string? reason)
    {
        Update(serial, d => d with { Held = reason }, reason is null ? null : $"held: {reason}");
    }

    /// <summary>
    /// Which process likely holds a Pod. Only Auris Service is named: another bench cannot be told apart from a
    /// <c>ctl</c> client by process name, so it is mentioned rather than listed.
    /// </summary>
    public static string LikelyHolders()
    {
        var services = Process.GetProcessesByName("Auris.Service").Select(p => $"Auris.Service (pid {p.Id})").ToList();
        return services.Count == 0
            ? "no Auris Service is running; another bench may hold it"
            : "running: " + string.Join(", ", services);
    }

    private async Task ProcessAsync()
    {
        await foreach (var (path, arrived, loader) in _events.Reader.ReadAllAsync())
        {
            try
            {
                if (loader)
                {
                    OnLoader(path, arrived);
                }
                else
                {
                    OnPod(path, arrived);
                }
            }
            catch (Exception ex) when (ex is BenchException or InvalidOperationException)
            {
                _trace.Write(TraceLayer.Device, "error", $"{path}: {ex.Message}");
            }
        }
    }

    private void OnPod(string path, bool arrived)
    {
        var serial = arrived ? UsbPods.SerialFromPath(path) : SerialOf(path);
        if (serial is null)
        {
            return;
        }

        if (arrived)
        {
            Remember(path, serial);
            Update(serial, d => d with { Presence = PodPresence.Running, PodPath = path, Held = null }, $"running ({path})");
            return;
        }

        // A removed interface is an unplug, or a disable: the device node of a disabled device stays, with a problem.
        var status = DeviceNodes.InstanceIdFromPath(path) is { } instance ? DeviceNodes.Status(instance) : default;
        Update(serial, d => d with
        {
            PodPath = null,
            Held = null,
            Presence = status.Disabled ? PodPresence.Disabled : d.LoaderPath is not null ? PodPresence.InLoader : PodPresence.Absent,
        }, status.Disabled ? "disabled (the device node stays, with problem 22)" : "Auris interface removed");
    }

    private void OnLoader(string path, bool arrived)
    {
        if (!arrived)
        {
            if (SerialOf(path) is { } gone)
            {
                Update(gone, d => d with
                {
                    LoaderPath = null,
                    LoaderDrive = false,
                    Presence = d.PodPath is not null ? PodPresence.Running : PodPresence.Absent,
                }, "left the loader");
            }

            return;
        }

        if (DeviceNodes.InstanceIdFromPath(path) is not { } instance)
        {
            return;
        }

        // Entered by the firmware the loader is a single-interface device, the serial in its path; entered by the button
        // it is composite (its drive enabled) and the serial is on the parent device (docs/service/23-pod-firmware-update.md §23.2).
        var composite = instance.Contains("&MI_", StringComparison.OrdinalIgnoreCase);
        var device = composite ? DeviceNodes.ParentId(instance) : instance;
        if (device is null || !device.StartsWith(LoaderDevicePrefix + @"\", StringComparison.OrdinalIgnoreCase))
        {
            _trace.Write(TraceLayer.Device, "loader", $"a PICOBOOT interface that is not an RP2350 loader: {instance}");
            return;
        }

        var serial = device[(LoaderDevicePrefix.Length + 1)..];
        if (serial.Length == 0 || serial.Contains('&'))
        {
            _trace.Write(TraceLayer.Device, "loader", $"a loader with no usable serial: {device}");
            return;
        }

        Remember(path, serial);
        Update(serial, d => d with { Presence = PodPresence.InLoader, LoaderPath = path, LoaderDrive = composite }, composite ? "in the loader, its drive enabled (button)" : "in the loader");
    }

    private void OnPower(bool sleeping)
    {
        lock (_gate)
        {
            // Windows sends two resume notifications (automatic, then user-present): one wake is reported.
            if (_sleeping == sleeping)
            {
                return;
            }

            _sleeping = sleeping;
            if (sleeping)
            {
                _lastSuspendMs = Math.Round(_trace.NowMs, 3);
            }
            else
            {
                _lastResumeMs = Math.Round(_trace.NowMs, 3);
            }
        }

        _trace.Write(TraceLayer.Device, "host", sleeping ? "the PC is going to sleep: the Pod's bus suspends" : "the PC woke: the bus resumes, same session");
        _bench?.NotifyChanged();
    }

    private void Remember(string path, string serial)
    {
        lock (_gate)
        {
            _serialByPath[path] = serial.ToUpperInvariant();
        }
    }

    private string? SerialOf(string path)
    {
        lock (_gate)
        {
            return _serialByPath.GetValueOrDefault(path);
        }
    }

    private void Update(string serial, Func<DeviceRecord, DeviceRecord> change, string? note)
    {
        serial = serial.ToUpperInvariant();
        DeviceRecord before, after;
        lock (_gate)
        {
            before = _devices.GetValueOrDefault(serial) ?? new DeviceRecord(serial, PodPresence.Absent, null, null, false, null, 0, 0);
            after = change(before);
            if (after.Presence != before.Presence)
            {
                after = after with { SinceMs = Math.Round(_trace.NowMs, 3), Transitions = before.Transitions + 1 };
            }

            _devices[serial] = after;
        }

        if (note is not null)
        {
            _trace.Write(TraceLayer.Device, after.Presence.ToString().ToLowerInvariant(), $"{serial}: {note}");
        }

        Changed?.Invoke(after);
        _bench?.NotifyChanged();
    }

    private JsonNode DevicesJson()
    {
        lock (_gate)
        {
            return new JsonObject(_devices.OrderBy(p => p.Key).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value.ToJson())));
        }
    }

    private JsonNode HostJson()
    {
        lock (_gate)
        {
            return new JsonObject { ["sleeping"] = _sleeping, ["lastSuspendAt"] = _lastSuspendMs, ["lastResumeAt"] = _lastResumeMs };
        }
    }

    public void Dispose()
    {
        foreach (var monitor in _monitors)
        {
            monitor.Dispose();
        }

        _monitors.Clear();
        _events.Writer.TryComplete();
    }
}
