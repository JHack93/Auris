using System.Collections.Concurrent;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Discovery.Usb;
using Auris.Service.Pods;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Auris.Service.Tests.Discovery;

/// <summary>
/// src/Auris.Service/CLAUDE.md §3.2, §7 step 2, §9 — real USB discovery logic, run inside the full service composition with
/// only the two native seams (CM notifications, WinUSB open) replaced.
/// </summary>
public class UsbPodDiscoveryTests
{
    private static readonly Dictionary<string, string?> UsbOn = new()
    {
        ["Auris:Pod:UsbEnabled"] = "true",
        ["Auris:Pod:HandshakeTimeout"] = "00:00:07",
    };

    private static async Task<(AurisTestHost Host, FakeUsb Usb)> StartAsync(Action<FakeUsb>? arrange = null)
    {
        var usb = new FakeUsb();
        arrange?.Invoke(usb);
        var host = await AurisTestHost.StartAsync(settings: UsbOn, services: s =>
        {
            s.AddSingleton<IUsbDeviceInterfaceMonitor>(usb);
            s.AddSingleton<IUsbPodDeviceOpener>(usb);
        });
        return (host, usb);
    }

    [Fact]
    public async Task PodPresentAtStartup_IsFoundByEnumeration_AndALiveDuplicateIsMerged()
    {
        SimulatedPodDevice pod = null!;
        var (host, usb) = await StartAsync(u =>
        {
            pod = u.Connect(@"\\?\usb#pod1", "USB-POD-1", present: true);
            u.ArriveDuringStart = @"\\?\USB#POD1"; // the same interface, reported live while enumerating (paths compare case-insensitively)
        });
        await using var owned = host;

        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);
        Assert.Equal(StateSyncFlags.None, (await pod.NextStateSyncAsync()).Flags);
        Assert.Equal(1, usb.OpenCount(@"\\?\usb#pod1"));
        Assert.Equal(Auris.Contracts.Protocol.ProtocolInfo.Version, (await host.GetPodAsync("USB-POD-1")).ProtocolVersion);
    }

    [Fact]
    public async Task UsbTransport_GetsTheDeploymentHandshakeTimeout()
    {
        var (host, usb) = await StartAsync(u => u.Connect(@"\\?\usb#pod1", "USB-POD-1", present: true));
        await using var owned = host;

        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);
        Assert.Equal(TimeSpan.FromSeconds(7), usb.HandshakeTimeoutFor(@"\\?\usb#pod1"));
    }

    [Fact]
    public async Task DeviceThatIsNotAnAurisPod_IsNeverSurfaced()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;

        usb.Connect(@"\\?\usb#mouse", "MOUSE-1", vendorId: 0x046D);
        usb.Connect(@"\\?\usb#noserial", "");
        usb.Connect(@"\\?\usb#good", "USB-POD-1");

        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);
        Assert.True(usb.WasDisposedWithoutTransport(@"\\?\usb#mouse"));
        Assert.True(usb.WasDisposedWithoutTransport(@"\\?\usb#noserial"));
        Assert.Equal("USB-POD-1", Assert.Single((PodInfo[])(await host.RunOkAsync("list-pods")).Data!).Serial);
    }

    [Fact]
    public async Task Removal_ReportsTheDeparture_AndReplugIsANewSession()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;
        usb.Connect(@"\\?\usb#pod1", "USB-POD-1");
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);
        await host.RunOkAsync("set-name --serial USB-POD-1 --name Desk");

        usb.Remove(@"\\?\usb#pod1");
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Disconnected);

        var mark = host.Events.Mark();
        var replugged = usb.Connect(@"\\?\usb#pod1", "USB-POD-1");
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned, mark);
        Assert.Equal(ControlMessageId.HandshakeRequest, replugged.ReceivedIds[0]);
    }

    [Fact]
    public async Task RemovalOfAnUnknownPath_IsIgnored()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;
        usb.Connect(@"\\?\usb#pod1", "USB-POD-1");
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);

        usb.Remove(@"\\?\usb#never-seen");
        usb.Connect(@"\\?\usb#pod2", "USB-POD-2"); // processed after the removal: a sync point
        await host.Events.WaitForPodStatusAsync("USB-POD-2", PodStatus.Orphaned);

        Assert.True((await host.GetPodAsync("USB-POD-1")).Connected);
    }

    [Fact]
    public async Task OpenFailures_AndDevicesWithoutAControlChannel_AreSkipped()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;

        usb.FailOpen(@"\\?\usb#busy");
        usb.Connect(@"\\?\usb#nopipes", "USB-NOPIPES", createTransportFails: true);
        usb.Connect(@"\\?\usb#good", "USB-POD-1");

        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);
        Assert.True(usb.WasDisposedWithoutTransport(@"\\?\usb#nopipes"));
        Assert.Single((PodInfo[])(await host.RunOkAsync("list-pods")).Data!);
    }

    /// <summary>Stands in for both native seams; devices behind it are in-memory simulated Pods.</summary>
    private sealed class FakeUsb : IUsbDeviceInterfaceMonitor, IUsbPodDeviceOpener
    {
        private readonly ConcurrentDictionary<string, Device> _devices = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, int> _opens = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentBag<string> _failing = [];
        private Action<string>? _arrived;
        private Action<string>? _removed;

        public string? ArriveDuringStart { get; set; }

        public SimulatedPodDevice Connect(string path, string serial, ushort vendorId = PodIdentityPolicy.VendorId, bool present = false, bool createTransportFails = false)
        {
            var device = new Device(new PodIdentity(vendorId, PodIdentityPolicy.ProductId, serial), new SimulatedPodDevice(serial, TimeSpan.FromSeconds(3)), createTransportFails);
            _devices[path] = device;
            if (!present)
            {
                _arrived!(path);
            }

            return device.Pod;
        }

        public void FailOpen(string path)
        {
            _failing.Add(path);
            _arrived!(path);
        }

        public void Remove(string path)
        {
            if (_devices.TryGetValue(path, out var device))
            {
                device.Pod.Disconnect();
            }

            _removed!(path);
        }

        public int OpenCount(string path) => _opens.GetValueOrDefault(path);

        public TimeSpan? HandshakeTimeoutFor(string path) => _devices[path].HandshakeTimeout;

        public bool WasDisposedWithoutTransport(string path) => _devices[path] is { Disposed: true, HandshakeTimeout: null };

        void IUsbDeviceInterfaceMonitor.Start(Guid interfaceClass, Action<string> arrived, Action<string> removed)
        {
            Assert.Equal(PodIdentityPolicy.DeviceInterfaceGuid, interfaceClass);
            _arrived = arrived;
            _removed = removed;
            if (ArriveDuringStart is { } path)
            {
                arrived(path);
            }
        }

        IReadOnlyList<string> IUsbDeviceInterfaceMonitor.EnumeratePresent(Guid interfaceClass) => [.. _devices.Keys];

        IUsbPodDeviceHandle IUsbPodDeviceOpener.Open(string devicePath)
        {
            _opens.AddOrUpdate(devicePath, 1, (_, n) => n + 1);
            if (_failing.Contains(devicePath) || !_devices.TryGetValue(devicePath, out var device))
            {
                throw new IOException("The device is busy.");
            }

            return device;
        }

        void IDisposable.Dispose()
        {
        }

        private sealed class Device(PodIdentity identity, SimulatedPodDevice pod, bool createTransportFails) : IUsbPodDeviceHandle
        {
            public PodIdentity Identity { get; } = identity;

            public SimulatedPodDevice Pod { get; } = pod;

            public bool Disposed { get; private set; }

            public TimeSpan? HandshakeTimeout { get; private set; }

            public IPodTransport CreateTransport(TimeSpan handshakeTimeout)
            {
                if (createTransportFails)
                {
                    throw new InvalidDataException("The interface has no Interrupt IN/OUT endpoint pair.");
                }

                HandshakeTimeout = handshakeTimeout;
                return new TimeoutOverride(Pod.HostTransport, handshakeTimeout);
            }

            public void Dispose() => Disposed = true;
        }

        /// <summary>The USB source, not the simulated device, decides the handshake timeout (§16.2).</summary>
        private sealed class TimeoutOverride(IPodTransport inner, TimeSpan handshakeTimeout) : IPodTransport
        {
            public TimeSpan HandshakeTimeout => handshakeTimeout;

            public ValueTask<int> ReadFrameAsync(Memory<byte> buffer, CancellationToken cancellationToken) => inner.ReadFrameAsync(buffer, cancellationToken);

            public ValueTask WriteFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) => inner.WriteFrameAsync(frame, cancellationToken);

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }
}
