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
/// docs/service/03-macro-architecture.md §3.2, docs/service/07-startup.md §7 step 2, docs/service/09-debug-bridge.md §9 — real USB discovery logic, run inside the full service composition with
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

    /// <summary>
    /// docs/service/03-macro-architecture.md §3.2 — "Disable device" in Device Manager. Windows asks whether we will let go; the handle is closed inside
    /// that callback, and the Pod must then be reported as departed like any other disconnect rather than lingering
    /// attached to a transport that can no longer reach it.
    /// </summary>
    [Fact]
    public async Task QueryRemove_ReportsTheDeparture_AndTheLaterInterfaceRemovalIsANoOp()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;
        usb.Connect(@"\\?\usb#pod1", "USB-POD-1");
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);
        await host.RunOkAsync("set-name --serial USB-POD-1 --name Desk");

        usb.Lifecycle(@"\\?\usb#pod1", UsbDeviceLifecycle.QueryRemove);
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Disconnected);

        // The device really does go away afterwards; nothing is attached for that path any more, so it changes nothing.
        usb.Remove(@"\\?\usb#pod1");
        usb.Connect(@"\\?\usb#pod2", "USB-POD-2"); // processed after it: a sync point
        await host.Events.WaitForPodStatusAsync("USB-POD-2", PodStatus.Orphaned);
        Assert.False((await host.GetPodAsync("USB-POD-1")).Connected);
    }

    /// <summary>
    /// docs/service/03-macro-architecture.md §3.2 — the case that makes the reopen path necessary rather than tidy. Someone else vetoed the removal after
    /// we had already let go, so no interface removal or arrival will ever be reported: without reopening on our own
    /// the Pod would stay dead until physically replugged, which is worse than the reboot prompt we started from.
    /// </summary>
    [Fact]
    public async Task QueryRemoveFailed_ReopensTheDevice_BecauseNoArrivalWillEverBeReported()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;
        usb.Connect(@"\\?\usb#pod1", "USB-POD-1");
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);
        await host.RunOkAsync("set-name --serial USB-POD-1 --name Desk"); // docs/service/06-entity-lifecycle.md §6.1: otherwise the orphan is pruned, not disconnected

        usb.Lifecycle(@"\\?\usb#pod1", UsbDeviceLifecycle.QueryRemove);
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Disconnected);

        // The device never left, so the interface is still there to be opened again.
        var mark = host.Events.Mark();
        usb.Lifecycle(@"\\?\usb#pod1", UsbDeviceLifecycle.QueryRemoveFailed);

        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned, mark);
        Assert.Equal(2, usb.OpenCount(@"\\?\usb#pod1"));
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

    /// <summary>docs/service/21-pipe-surface-audit.md §21: "I plugged it in and nothing happened" now has an answer a client can read.</summary>
    [Fact]
    public async Task ListRejected_SaysWhatWasRefused_AndWhy()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;

        usb.FailOpen(@"\\?\usb#busy");
        usb.Connect(@"\\?\usb#mouse", "MOUSE-1", vendorId: 0x046D);
        usb.Connect(@"\\?\usb#nopipes", "USB-NOPIPES", createTransportFails: true);
        usb.Connect(@"\\?\usb#good", "USB-POD-1");
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned); // processed after the three refusals

        var rejected = (IReadOnlyList<RejectedDeviceInfo>)(await host.RunOkAsync("list-rejected")).Data!;

        Assert.Equal(3, rejected.Count);
        Assert.Equal(RejectionCategory.OpenFailed, Assert.Single(rejected, r => r.Path == @"\\?\usb#busy").Category);
        Assert.Equal(RejectionCategory.NotAPod, Assert.Single(rejected, r => r.Path == @"\\?\usb#mouse").Category);
        var noPipes = Assert.Single(rejected, r => r.Path == @"\\?\usb#nopipes");
        Assert.Equal(RejectionCategory.NoControlChannel, noPipes.Category);
        Assert.Contains("Interrupt", noPipes.Reason);
        Assert.DoesNotContain(rejected, r => r.Path == @"\\?\usb#good");
    }

    [Fact]
    public async Task ReEnumerate_CountsARepeatedRefusalAsOneDevice()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;
        usb.Connect(@"\\?\usb#mouse", "MOUSE-1", vendorId: 0x046D);
        usb.Connect(@"\\?\usb#good", "USB-POD-1");
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);

        var result = await host.RunOkAsync("re-enumerate --pods");
        Assert.Equal(ReenumerateOutcome.Reenumerated, Assert.Single((ReenumerateResultInfo[])result.Data!, r => r.Name == "winusb").Outcome);

        var mouse = Assert.Single((IReadOnlyList<RejectedDeviceInfo>)(await host.RunOkAsync("list-rejected")).Data!);
        Assert.Equal(2, mouse.Count);
        Assert.True(mouse.LastSeenUtc >= mouse.FirstSeenUtc);
        Assert.Equal(1, usb.OpenCount(@"\\?\usb#good")); // an attached Pod is skipped, not reopened
    }

    /// <summary>docs/service/21-pipe-surface-audit.md §21: a missed arrival used to be recoverable only by restarting the service.</summary>
    [Fact]
    public async Task ReEnumerate_PicksUpAPodWhoseArrivalWasMissed()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;

        usb.Connect(@"\\?\usb#pod1", "USB-POD-1", present: true); // present, but no notification was ever delivered
        await host.RunOkAsync("re-enumerate --pods");

        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);
    }

#if AURIS_DEV_TOOLS
    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21 / backlog J3: <c>drop-pod</c> closes the transport of a Pod that never left. The source used to keep the path
    /// attached to that closed transport, so re-enumerate skipped it and only a physical replug brought the Pod back.
    /// </summary>
    [Fact]
    public async Task DroppedPod_IsOpenedAgainByReEnumerate_AsAFreshSession()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;
        usb.Connect(@"\?\usb#pod1", "USB-POD-1");
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);
        await host.RunOkAsync("set-name --serial USB-POD-1 --name Desk"); // docs/service/06-entity-lifecycle.md §6.1: otherwise the orphan is pruned, not disconnected

        await host.RunOkAsync("drop-pod --serial USB-POD-1");
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Disconnected);

        var mark = host.Events.Mark();
        var reopened = usb.Renew(@"\?\usb#pod1"); // still plugged in: the next open gets a live session
        await host.RunOkAsync("re-enumerate --pods");

        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned, mark);
        Assert.Equal(2, usb.OpenCount(@"\?\usb#pod1"));
        Assert.Equal(ControlMessageId.HandshakeRequest, reopened.ReceivedIds[0]);
    }
#endif

    [Fact]
    public async Task ADeviceThatOpensAfterAllIsNoLongerListedAsRejected()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;
        usb.FailOpen(@"\\?\usb#pod1");
        usb.Connect(@"\\?\usb#other", "USB-POD-2");
        await host.Events.WaitForPodStatusAsync("USB-POD-2", PodStatus.Orphaned);
        Assert.Single((IReadOnlyList<RejectedDeviceInfo>)(await host.RunOkAsync("list-rejected")).Data!);

        usb.Heal(@"\\?\usb#pod1");
        usb.Connect(@"\\?\usb#pod1", "USB-POD-1"); // the driver arrived late; the same interface now opens
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);

        Assert.Empty((IReadOnlyList<RejectedDeviceInfo>)(await host.RunOkAsync("list-rejected")).Data!);
    }

    /// <summary>
    /// docs/service/03-macro-architecture.md §3.2: a Pod another process holds — a development Service meeting the installed one's Pod — is reported as in use,
    /// not as a broken device, and is picked up by a re-enumerate once the holder lets go.
    /// </summary>
    [Theory]
    [InlineData(5)]  // ERROR_ACCESS_DENIED — what WinUSB's exclusivity actually returns
    [InlineData(32)] // ERROR_SHARING_VIOLATION
    public async Task ADeviceHeldByAnotherProcess_IsReportedInUse_AndPickedUpOnceFreed(int win32Error)
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;
        usb.Connect(@"\\?\usb#pod1", "USB-POD-1", present: true);
        usb.HoldElsewhere(@"\\?\usb#pod1", win32Error);
        usb.Connect(@"\\?\usb#other", "USB-POD-2");
        await host.Events.WaitForPodStatusAsync("USB-POD-2", PodStatus.Orphaned); // processed after the refusal

        var held = Assert.Single((IReadOnlyList<RejectedDeviceInfo>)(await host.RunOkAsync("list-rejected")).Data!);
        Assert.Equal(RejectionCategory.InUse, held.Category);
        Assert.Equal(@"\\?\usb#pod1", held.Path);

        usb.Heal(@"\\?\usb#pod1"); // the other process let go; no notification says so
        await host.RunOkAsync("re-enumerate --pods");

        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);
        Assert.Empty((IReadOnlyList<RejectedDeviceInfo>)(await host.RunOkAsync("list-rejected")).Data!);
    }

    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21: the refused list is pushed whole as <c>rejected-changed</c> when a device is
    /// refused and again when it opens after all, so a client showing it never has to re-ask.
    /// </summary>
    [Fact]
    public async Task ARefusal_AndItsClearing_ArePushedAsRejectedChanged()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;
        var mark = host.Events.Mark();
        usb.Connect(@"\\?\usb#pod1", "USB-POD-1", present: true);
        usb.HoldElsewhere(@"\\?\usb#pod1", 5);
        usb.Connect(@"\\?\usb#other", "USB-POD-2");

        var refused = await host.Events.WaitForDataAsync(PipeEventNames.RejectedChanged, d => d.GetArrayLength() == 1, mark);
        Assert.Equal(@"\\?\usb#pod1", refused[0].GetProperty("path").GetString());

        mark = host.Events.Mark();
        usb.Heal(@"\\?\usb#pod1");
        await host.RunOkAsync("re-enumerate --pods");

        await host.Events.WaitForAsync(PipeEventNames.RejectedChanged, d => d.GetArrayLength() == 0, mark);
    }

    [Fact]
    public async Task ADeviceThatFailsForAnyOtherReason_IsStillOpenFailed()
    {
        var (host, usb) = await StartAsync();
        await using var owned = host;
        usb.FailOpen(@"\\?\usb#broken");
        usb.Connect(@"\\?\usb#good", "USB-POD-1");
        await host.Events.WaitForPodStatusAsync("USB-POD-1", PodStatus.Orphaned);

        var broken = Assert.Single((IReadOnlyList<RejectedDeviceInfo>)(await host.RunOkAsync("list-rejected")).Data!);
        Assert.Equal(RejectionCategory.OpenFailed, broken.Category);
    }

    [Fact]
    public async Task Health_ReportsTheUsbSourceStarted()
    {
        var (host, _) = await StartAsync();
        await using var owned = host;

        var health = (HealthInfo)(await host.RunOkAsync("health")).Data!;

        Assert.Contains(health.Sources, s => s is { Name: "winusb", Kind: DiscoverySourceKind.Pod, State: DiscoverySourceState.Running });
    }

    /// <summary>Stands in for both native seams; devices behind it are in-memory simulated Pods.</summary>
    private sealed class FakeUsb : IUsbDeviceInterfaceMonitor, IUsbPodDeviceOpener
    {
        private readonly ConcurrentDictionary<string, Device> _devices = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, int> _opens = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Exception> _failing = new(StringComparer.OrdinalIgnoreCase);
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
            _failing[path] = new IOException("The device is broken.");
            _arrived!(path);
        }

        /// <summary>Another process holds the device: <c>CreateFile</c> fails the way WinUSB's exclusivity makes it fail.</summary>
        public void HoldElsewhere(string path, int win32Error = 5 /* ERROR_ACCESS_DENIED */)
        {
            _failing[path] = new System.ComponentModel.Win32Exception(win32Error);
            _arrived!(path);
        }

        /// <summary>The device stops failing to open; the next arrival for it succeeds.</summary>
        public void Heal(string path) => _failing.TryRemove(path, out _);

        public void Remove(string path)
        {
            if (_devices.TryGetValue(path, out var device))
            {
                device.Pod.Disconnect();
            }

            _removed!(path);
        }

        /// <summary>
        /// Stands in for the PnP callback of docs/service/03-macro-architecture.md §3.2. The real one has already closed the handle by the time it reports,
        /// so the simulated Pod is disconnected here for the two actions where that is true. A vetoed removal leaves
        /// the interface present and openable, which the fake models by giving the same device a fresh session.
        /// </summary>
        public void Lifecycle(string path, UsbDeviceLifecycle lifecycle)
        {
            var device = _devices[path];
            var callback = device.OnLifecycle!; // captured first: renewing below replaces the session, not the wiring
            switch (lifecycle)
            {
                case UsbDeviceLifecycle.QueryRemove:
                case UsbDeviceLifecycle.RemovePending:
                    device.Pod.Disconnect();
                    break;
                case UsbDeviceLifecycle.QueryRemoveFailed:
                    device.Renew();
                    break;
            }

            callback(lifecycle);
        }

        public int OpenCount(string path) => _opens.GetValueOrDefault(path);

        /// <summary>The device stays plugged in but its old session is dead: the next open gets a new one, returned here.</summary>
        public SimulatedPodDevice Renew(string path)
        {
            var device = _devices[path];
            device.Renew();
            return device.Pod;
        }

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
            if (_failing.TryGetValue(devicePath, out var failure))
            {
                throw failure;
            }

            if (!_devices.TryGetValue(devicePath, out var device))
            {
                throw new IOException("No such device.");
            }

            return device;
        }

        void IDisposable.Dispose()
        {
        }

        private sealed class Device(PodIdentity identity, SimulatedPodDevice pod, bool createTransportFails) : IUsbPodDeviceHandle
        {
            public PodIdentity Identity { get; } = identity;

            public SimulatedPodDevice Pod { get; private set; } = pod;

            /// <summary>The device is still here and about to be opened again: give it a session that is not the dead one.</summary>
            public void Renew() => Pod = new SimulatedPodDevice(Identity.Serial, TimeSpan.FromSeconds(3));

            public bool Disposed { get; private set; }

            public TimeSpan? HandshakeTimeout { get; private set; }

            public Action<UsbDeviceLifecycle>? OnLifecycle { get; private set; }

            public IPodTransport CreateTransport(TimeSpan handshakeTimeout, Action<UsbDeviceLifecycle> onLifecycle)
            {
                if (createTransportFails)
                {
                    throw new InvalidDataException("The interface has no Interrupt IN/OUT endpoint pair.");
                }

                HandshakeTimeout = handshakeTimeout;
                OnLifecycle = onLifecycle;
                return new TimeoutOverride(Pod.HostTransport, handshakeTimeout);
            }

            public void Dispose() => Disposed = true;
        }

        /// <summary>The USB source, not the simulated device, decides the handshake timeout (docs/service/16-pod-protocol.md §16.2).</summary>
        private sealed class TimeoutOverride(IPodTransport inner, TimeSpan handshakeTimeout) : IPodTransport
        {
            public TimeSpan HandshakeTimeout => handshakeTimeout;

            public ValueTask<int> ReadFrameAsync(Memory<byte> buffer, CancellationToken cancellationToken) => inner.ReadFrameAsync(buffer, cancellationToken);

            public ValueTask WriteFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) => inner.WriteFrameAsync(frame, cancellationToken);

            public bool HasDataChannel => inner.HasDataChannel;

            public ValueTask<int> ReadDataAsync(Memory<byte> buffer, CancellationToken cancellationToken) => inner.ReadDataAsync(buffer, cancellationToken);

            public ValueTask WriteDataAsync(ReadOnlyMemory<byte> packet, CancellationToken cancellationToken) => inner.WriteDataAsync(packet, cancellationToken);

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }
}
