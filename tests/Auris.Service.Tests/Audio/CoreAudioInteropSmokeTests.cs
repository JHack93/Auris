using System.Diagnostics;
using System.Runtime.Versioning;
using Auris.Service.Audio;
using Auris.Service.Discovery.CoreAudio;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Auris.Service.Tests.Audio;

/// <summary>
/// Smoke tests of the real MMDevice API / Configuration Manager interop on whatever audio endpoints the machine has. They
/// exercise COM marshaling and callback registration, never change anything by default, and pass trivially on a machine
/// with no audio. The one write test needs <c>AURIS_CORE_AUDIO_WRITE_TESTS=1</c>: it nudges a capture endpoint's volume
/// by 1% and restores it.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
public class CoreAudioInteropSmokeTests(ITestOutputHelper output)
{
    private const string WriteTestsVariable = "AURIS_CORE_AUDIO_WRITE_TESTS";

    [Fact]
    public void Enumeration_DescribesEveryActiveEndpoint_WithItsHardwareLineage()
    {
        using var system = new WindowsCoreAudioSystem();

        foreach (var id in system.EnumerateActiveEndpointIds())
        {
            var info = system.TryDescribeActive(id);
            Assert.NotNull(info);
            Assert.Equal(id, info.EndpointId);
            Assert.False(string.IsNullOrWhiteSpace(info.FriendlyName));
            if (info.HardwareInstanceId is { } hardware)
            {
                Assert.False(AudioHardwareLineage.IsUsbInterfaceFunction(hardware));
            }

            output.WriteLine($"{info.Flow,-7} {info.FriendlyName}\n        hardware={info.HardwareInstanceId ?? "-"} " +
                $"serial-key={(AudioIdentityKeys.HardwareSerial(info.HardwareInstanceId) is null ? "no" : "yes")} " +
                $"container={info.ContainerId?.ToString() ?? "-"} container-key={(AudioIdentityKeys.Container(info.ContainerId) is null ? "no" : "yes")}");
        }
    }

    /// <summary>
    /// The lineage read from sources that exist when an endpoint arrives (its topology filter, its own property store)
    /// must equal the one read from its device node, which only exists once it has settled — otherwise a live arrival
    /// and a bootstrap would describe one endpoint differently (docs/service/17-audio-endpoint-identity.md §17.3).
    /// </summary>
    [Fact]
    public void ArrivalSafeLineage_MatchesTheEndpointNodes()
    {
        using var system = new WindowsCoreAudioSystem();

        foreach (var id in system.EnumerateActiveEndpointIds())
        {
            var arrival = system.TryDescribeActive(id, endpointNodeFallback: false)!;
            var settled = system.ReadLineage(@"SWD\MMDEVAPI\" + id);
            output.WriteLine($"{arrival.Flow,-7} {arrival.FriendlyName}\n        arrival: {arrival.HardwareInstanceId ?? "-"} {arrival.ContainerId?.ToString() ?? "-"}" +
                $"\n        node:    {settled.HardwareInstanceId ?? "-"} {settled.ContainerId?.ToString() ?? "-"}");

            Assert.Equal(settled.HardwareInstanceId, arrival.HardwareInstanceId);
            Assert.Equal(settled.ContainerId, arrival.ContainerId);
        }
    }

    [Fact]
    public void EveryActiveEndpoint_HasADistinctIdentity_FromNonEditableDataAlone()
    {
        using var system = new WindowsCoreAudioSystem();
        var infos = system.EnumerateActiveEndpointIds().Select(id => system.TryDescribeActive(id)!).ToArray();

        foreach (var info in infos)
        {
            output.WriteLine($"{info.Flow,-7} {info.FriendlyName}\n        endpoint-name='{info.EndpointName}' adapter='{info.AdapterName}' " +
                $"slot={info.Slot?.ToString() ?? "-"} form-factor={info.FormFactor?.ToString() ?? "-"}");
            Assert.NotNull(info.Slot);
            Assert.False(string.IsNullOrWhiteSpace(info.AdapterName));
        }

        // Within one hardware device and flow, every endpoint has its own slot…
        Assert.All(infos.GroupBy(i => (i.HardwareInstanceId, i.Flow)), group =>
            Assert.Equal(group.Count(), group.Select(i => i.Slot).Distinct().Count()));

        // …so every endpoint yields a key of its own at the Location tier, without looking at any name.
        var locationKeys = infos.Select(i => AudioIdentityKeys.For(AudioMatchTier.Location, AudioIdentitySnapshot.From(i))).ToArray();
        Assert.DoesNotContain(null, locationKeys);
        Assert.Equal(locationKeys.Length, locationKeys.Distinct().Count());
    }

    [Fact]
    public void UnknownEndpoint_IsNotDescribed_AndCannotBeOpened()
    {
        using var system = new WindowsCoreAudioSystem();

        Assert.Null(system.TryDescribeActive("{0.0.1.00000000}.{00000000-0000-0000-0000-000000000000}"));
        Assert.Throws<AudioEndpointUnavailableException>(() => system.Open("{0.0.1.00000000}.{00000000-0000-0000-0000-000000000000}"));
    }

    /// <summary>
    /// An id that is not an MMDevice id at all — a simulated endpoint's, asked of this backend first by the composite
    /// provider when both run side by side. GetDevice answers E_INVALIDARG, which the runtime surfaces as an
    /// ArgumentException rather than a COMException; it must still read as "not mine", not escape and suspend the
    /// pair (found running Auris Nexus against a Development Service with simulation on, 2026-09-22).
    /// </summary>
    [Fact]
    public void ForeignEndpointId_CannotBeOpened_AndSaysSoInsteadOfThrowingSomethingElse()
    {
        using var system = new WindowsCoreAudioSystem();
        var backend = new CoreAudioBackend(new WindowsCoreAudioSystem(), NullLogger<CoreAudioBackend>.Instance);

        Assert.Throws<AudioEndpointUnavailableException>(() => system.Open("sim-capture-headset"));
        Assert.False(backend.TryOpen("sim-capture-headset", out var control));
        Assert.Null(control);
    }

    [Fact]
    public void NotificationRegistration_AndDisposal_Succeed()
    {
        var system = new WindowsCoreAudioSystem();
        system.Start(new NullHandler());
        Assert.Throws<InvalidOperationException>(() => system.Start(new NullHandler()));
        system.Dispose();
        system.Dispose(); // idempotent: the host disposes it once more at container teardown
    }

    [Fact]
    public void EveryActiveEndpoint_CanBeOpenedReadAndSubscribed_WithinAHotPathBudget()
    {
        using var system = new WindowsCoreAudioSystem();
        foreach (var id in system.EnumerateActiveEndpointIds())
        {
            using var control = system.Open(id);
            using (control.Subscribe(_ => { }))
            {
                var state = control.GetState();
                Assert.InRange(state.Volume, 0f, 1f);

                // docs/service/04-concurrency.md §4.2: reads happen inside a pair's mailbox, so they must stay far below human-interaction timescales.
                const int samples = 200;
                var watch = Stopwatch.StartNew();
                for (var i = 0; i < samples; i++)
                {
                    control.GetState();
                }

                var perRead = watch.Elapsed / samples;
                output.WriteLine($"{id}: volume={state.Volume:0.000} muted={state.Muted} read={perRead.TotalMilliseconds:0.000} ms");
                Assert.True(perRead < TimeSpan.FromMilliseconds(5), $"GetState took {perRead.TotalMilliseconds} ms");
            }
        }
    }

    [Fact]
    public async Task Backend_OverTheRealSystem_ReportsTheSameEndpointsAsEnumeration()
    {
        using var reference = new WindowsCoreAudioSystem();
        var expected = reference.EnumerateActiveEndpointIds().Order(StringComparer.OrdinalIgnoreCase).ToArray();

        var backend = new CoreAudioBackend(new WindowsCoreAudioSystem(), NullLogger<CoreAudioBackend>.Instance);
        var sink = new CollectingSink();
        await backend.StartAsync(sink, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        await backend.StopAsync(CancellationToken.None);

        Assert.Equal(expected, sink.Arrived.Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Write_OnARealCaptureEndpoint_IsNotifiedWithItsEventContext()
    {
        if (Environment.GetEnvironmentVariable(WriteTestsVariable) != "1")
        {
            output.WriteLine($"Skipped: set {WriteTestsVariable}=1 to allow a 1% volume change on a real capture endpoint.");
            return;
        }

        using var system = new WindowsCoreAudioSystem();
        var id = system.EnumerateActiveEndpointIds().FirstOrDefault(e => system.TryDescribeActive(e)?.Flow == Contracts.Pipe.AudioFlow.Capture);
        if (id is null)
        {
            output.WriteLine("Skipped: no active capture endpoint.");
            return;
        }

        using var control = system.Open(id);
        var original = control.GetState();
        var target = original.Volume >= 0.5f ? original.Volume - 0.01f : original.Volume + 0.01f;
        var context = Guid.NewGuid();
        var notified = new TaskCompletionSource<AudioChange>(TaskCreationOptions.RunContinuationsAsynchronously);

        using (control.Subscribe(change =>
        {
            if (change.EventContext == context)
            {
                notified.TrySetResult(change);
            }
        }))
        {
            try
            {
                var watch = Stopwatch.StartNew();
                control.SetVolume(target, context);
                var writeTime = watch.Elapsed;
                var change = await notified.Task.WaitAsync(TimeSpan.FromSeconds(3));
                output.WriteLine($"{id}: write={writeTime.TotalMilliseconds:0.000} ms, notified after {watch.Elapsed.TotalMilliseconds:0.0} ms");

                Assert.Equal(target, change.State.Volume, 0.001f);
                Assert.Equal(target, control.GetState().Volume, 0.001f);
            }
            finally
            {
                control.SetVolume(original.Volume, Guid.NewGuid());
            }
        }

        Assert.Equal(original.Volume, control.GetState().Volume, 0.001f);
    }

    private sealed class NullHandler : ICoreAudioNotificationHandler
    {
        public void OnDeviceAdded(string endpointId)
        {
        }

        public void OnDeviceRemoved(string endpointId)
        {
        }

        public void OnDeviceStateChanged(string endpointId, bool active)
        {
        }

        public void OnNameChanged(string endpointId)
        {
        }
    }

    private sealed class CollectingSink : IAudioDiscoverySink
    {
        private readonly Lock _gate = new();
        private readonly List<string> _arrived = [];

        public IReadOnlyList<string> Arrived
        {
            get
            {
                lock (_gate)
                {
                    return [.. _arrived];
                }
            }
        }

        public void OnSourceFailed(string source, string error)
        {
        }

        public void OnEndpointArrived(AudioEndpointInfo endpoint)
        {
            lock (_gate)
            {
                _arrived.Add(endpoint.EndpointId);
            }
        }

        public void OnEndpointDeparted(string endpointId)
        {
        }
    }
}
