using Auris.Contracts.Pipe;
using Microsoft.Extensions.Logging.Abstractions;
using Auris.Nexus.Client;

namespace Auris.Nexus.Tests.Infrastructure;

/// <summary>Sample payloads, so a test says what it is about rather than what a DTO's constructor wants.</summary>
internal static class Fixtures
{
    public static ServiceStatusInfo Ready(ServicePhase phase = ServicePhase.Ready) =>
        new(phase, "1.0.0-test", 1, 1, 1, 1);

    public static PodInfo Pod(string serial = "POD-1", string? pairedAudioId = "audio-1", PodStatus status = PodStatus.Paired) =>
        new(serial, "Desk Pod", status, Connected: true, ProtocolVersion: 1, FirmwareVersion: "0.1.0", pairedAudioId,
            Volume: null, Muted: null, StatusDetail: null);

    public static AudioInfo Audio(string id = "audio-1", params string[] pairedSerials) =>
        new(id, "{0.0.1.00000000}", "Headset G635 (Logitech)", "Headset G635", "Logitech", null,
            AudioFlow.Capture, AudioStatus.Active, Present: true, pairedSerials, null, null, null, null);

    public static PairStateInfo Pair(string serial = "POD-1", double volume = 42, bool muted = false) =>
        new(serial, "audio-1", PairChannelState.Operational, IsChangeInProgress: false, volume, muted,
            PodLive: true, AudioPresent: true, SwallowingStaleInput: false);

    public static TraceSummaryInfo Summary() =>
        new("POD-1", Seq: 1, DateTimeOffset.UnixEpoch, Bracket: 7, TraceOrigin.Pod, "volume", BracketOutcome.Discarded,
            Detail: "re-paired", FromVolume: 10, ToVolume: 20, FromMuted: null, ToMuted: null,
            FirstTs: DateTimeOffset.UnixEpoch, LastTs: DateTimeOffset.UnixEpoch, FrameCount: 15, Partial: true);

    public static NexusClient Client(FakeService service, NexusClientOptions? options = null) =>
        new(
            (options ?? new NexusClientOptions()) with { PipeName = service.PipeName },
            NullLogger<NexusClient>.Instance);
}
