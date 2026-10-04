using System.Threading.Channels;
using Auris.Contracts.Pipe;
using Auris.Service.Audio;
using Auris.Service.Discovery.CoreAudio;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Service.Tests.Audio;

/// <summary>
/// docs/service/03-macro-architecture.md §3.3 and the Core Audio backend checklist: the discovery logic over the native seam —
/// registration before enumeration, Active-only reporting, notification merging, renames and failure re-verification.
/// </summary>
public class CoreAudioBackendTests
{
    private static async Task<(CoreAudioBackend Backend, FakeCoreAudioSystem System, RecordingSink Sink)> StartAsync(Action<FakeCoreAudioSystem>? arrange = null)
    {
        var system = new FakeCoreAudioSystem();
        arrange?.Invoke(system);
        var backend = new CoreAudioBackend(system, NullLogger<CoreAudioBackend>.Instance);
        var sink = new RecordingSink();
        await backend.StartAsync(sink, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        return (backend, system, sink);
    }

    [Fact]
    public async Task Start_RegistersBeforeEnumerating_AndReportsOnlyActiveEndpoints()
    {
        var (backend, system, sink) = await StartAsync(s =>
        {
            s.Add("{mic}", "Mic", hardware: @"USB\VID_1&PID_2\SN", container: Guid.NewGuid());
            s.Add("{spk}", "Speakers", AudioFlow.Render);
            s.Add("{unplugged}", "Line In", active: false);
        });

        Assert.Equal(["start", "enumerate"], system.Calls);
        var arrived = sink.TakeAll().OfType<Arrived>().Select(a => a.Info).ToArray();
        Assert.Equal(["{mic}", "{spk}"], arrived.Select(a => a.EndpointId).Order());
        Assert.Equal(@"USB\VID_1&PID_2\SN", Assert.Single(arrived, a => a.EndpointId == "{mic}").HardwareInstanceId);

        await backend.StopAsync(CancellationToken.None);
        Assert.True(system.Disposed);
    }

    [Fact]
    public async Task Enumeration_AndALiveNotification_ForTheSameEndpoint_Merge()
    {
        var (backend, system, sink) = await StartAsync(s => s.Add("{mic}", "Mic"));
        system.Handler!.OnDeviceAdded("{mic}");
        system.Handler.OnDeviceStateChanged("{mic}", active: true);
        await sink.FlushAsync(backend, system);

        Assert.Single(sink.TakeAll().OfType<Arrived>());
    }

    [Fact]
    public async Task StateChanges_ReportArrivalAndDeparture_OnlyForActiveTransitions()
    {
        var (backend, system, sink) = await StartAsync(s => s.Add("{mic}", "Mic", active: false));
        Assert.Empty(sink.TakeAll());

        system.Get("{mic}").Active = true;
        system.Handler!.OnDeviceStateChanged("{mic}", active: true);
        Assert.IsType<Arrived>(await sink.NextAsync());

        system.Get("{mic}").Active = false;
        system.Handler.OnDeviceStateChanged("{mic}", active: false); // DEVICE_STATE_UNPLUGGED / DISABLED
        Assert.Equal(new Departed("{mic}"), await sink.NextAsync());

        system.Handler.OnDeviceRemoved("{mic}"); // already gone: no second departure
        system.Handler.OnDeviceRemoved("{never-reported}");
        await sink.FlushAsync(backend, system);
        Assert.Empty(sink.TakeAll());
    }

    [Fact]
    public async Task AddedNotification_ForAnEndpointNotYetActive_IsIgnoredUntilItBecomesActive()
    {
        var (backend, system, sink) = await StartAsync();
        system.Add("{new}", "New Mic", active: false);
        system.Handler!.OnDeviceAdded("{new}");
        await sink.FlushAsync(backend, system);
        Assert.Empty(sink.TakeAll());
    }

    [Fact]
    public async Task NameChange_IsReReportedWithBothNameHalves_OnlyWhenTheNameReallyChanged()
    {
        var (backend, system, sink) = await StartAsync(s => s.Add("{mic}", "Mic"));
        sink.TakeAll();

        system.Handler!.OnNameChanged("{mic}"); // spurious: same name
        system.Get("{mic}").Name = "Studio Mic";
        system.Handler.OnNameChanged("{mic}");
        system.Handler.OnNameChanged("{unknown}");

        var arrived = Assert.IsType<Arrived>(await sink.NextAsync());
        Assert.Equal(("Studio Mic (Fake Adapter)", "Studio Mic", "Fake Adapter"), (arrived.Info.FriendlyName, arrived.Info.EndpointName, arrived.Info.AdapterName));
        await sink.FlushAsync(backend, system);
        Assert.Empty(sink.TakeAll());
    }

    [Fact]
    public async Task ChangedIdentityMetadata_IsReReportedAsArrival()
    {
        var (backend, system, sink) = await StartAsync(s => s.Add("{mic}", "Mic"));
        sink.TakeAll();

        system.Get("{mic}").ContainerId = Guid.NewGuid();
        system.Handler!.OnDeviceStateChanged("{mic}", active: true);

        var arrived = Assert.IsType<Arrived>(await sink.NextAsync());
        Assert.Equal(system.Get("{mic}").ContainerId, arrived.Info.ContainerId);
    }

    [Fact]
    public async Task ReportUnavailable_DepartsAnEndpointThatIsGone_AndLeavesAPresentOneAlone()
    {
        var (backend, system, sink) = await StartAsync(s =>
        {
            s.Add("{gone}", "Gone");
            s.Add("{fine}", "Fine");
        });
        sink.TakeAll();

        system.Delete("{gone}"); // removed, but OnDeviceRemoved has not been delivered yet
        backend.ReportUnavailable("{gone}");
        backend.ReportUnavailable("{fine}");

        Assert.Equal(new Departed("{gone}"), await sink.NextAsync());
        await sink.FlushAsync(backend, system);
        Assert.Empty(sink.TakeAll());
    }

    [Fact]
    public async Task TryOpen_ReturnsFalse_ForAnEndpointThatCannotBeOpened()
    {
        var (backend, _, _) = await StartAsync(s => s.Add("{mic}", "Mic", active: false));

        Assert.False(backend.TryOpen("{mic}", out var none));
        Assert.Null(none);
        Assert.False(backend.TryOpen("{missing}", out _));
    }

    [Fact]
    public async Task EnumerationFailure_StillCompletesStart_AndLiveNotificationsKeepWorking()
    {
        var (backend, system, sink) = await StartAsync(s =>
        {
            s.FailEnumeration = true;
            s.Add("{mic}", "Mic");
        });
        Assert.Empty(sink.TakeAll());

        system.Handler!.OnDeviceAdded("{mic}");
        Assert.IsType<Arrived>(await sink.NextAsync());
    }

    // ------------------------------------------------------------------ sink

    private abstract record SinkEvent;

    private sealed record Arrived(AudioEndpointInfo Info) : SinkEvent;

    private sealed record Departed(string EndpointId) : SinkEvent;

    private sealed class RecordingSink : IAudioDiscoverySink
    {
        private readonly Channel<SinkEvent> _events = Channel.CreateUnbounded<SinkEvent>();

        public void OnEndpointArrived(AudioEndpointInfo endpoint) => _events.Writer.TryWrite(new Arrived(endpoint));

        public void OnEndpointDeparted(string endpointId) => _events.Writer.TryWrite(new Departed(endpointId));

        public void OnSourceFailed(string source, string error) => throw new InvalidOperationException($"Unexpected source failure: {error}");

        public async Task<SinkEvent> NextAsync() => await _events.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        public IReadOnlyList<SinkEvent> TakeAll()
        {
            var all = new List<SinkEvent>();
            while (_events.Reader.TryRead(out var e))
            {
                all.Add(e);
            }

            return all;
        }

        /// <summary>
        /// Waits until everything queued in the backend so far has been processed, using a probe endpoint whose arrival must
        /// come after it (the backend's queue is FIFO). The probe's own events are consumed.
        /// </summary>
        public async Task FlushAsync(CoreAudioBackend backend, FakeCoreAudioSystem system)
        {
            var probe = $"{{probe-{Guid.NewGuid():N}}}";
            system.Add(probe, "probe");
            system.Handler!.OnDeviceAdded(probe);
            var seen = new List<SinkEvent>();
            while (await NextAsync() is var e && !(e is Arrived a && a.Info.EndpointId == probe))
            {
                seen.Add(e);
            }

            system.Delete(probe);
            backend.ReportUnavailable(probe);
            while (await NextAsync() is var e && e != new Departed(probe))
            {
                seen.Add(e);
            }

            foreach (var e in seen)
            {
                _events.Writer.TryWrite(e); // put back what was not the probe's
            }
        }
    }
}
