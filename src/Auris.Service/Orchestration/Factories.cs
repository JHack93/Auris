using Auris.Service.Audio;
using Auris.Service.Diagnostics;
using Auris.Service.Pairing;
using Auris.Service.Pods;
using Auris.Service.Settings;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Orchestration;

public sealed class PodLinkFactory(
    IOrchestratorInbox inbox,
    TimeProvider timeProvider,
    ILoggerFactory loggerFactory,
    ISettingsManager? settings = null)
{
    /// <summary>
    /// docs/root/05-interoperability.md §5.3: a Dev-Release Service sends every Pod its tunables set right after the handshake; a normal release
    /// never sends one, and its Pods run on their own defaults.
    /// </summary>
#if AURIS_DEV_TOOLS
    private const bool ConfigureOnConnect = true;
#else
    private const bool ConfigureOnConnect = false;
#endif

    // The queue capacity is a restart setting, so it comes from the startup snapshot; the drain and the Bulk waits are read live.
    public PodLink Create(string serial) =>
        settings is null
            ? new(serial, inbox, timeProvider, loggerFactory.CreateLogger<PodLink>(), configureOnConnect: ConfigureOnConnect)
            : new(
                serial,
                inbox,
                timeProvider,
                loggerFactory.CreateLogger<PodLink>(),
                settings.Startup.PodSendQueueCapacity,
                () => TimeSpan.FromMilliseconds(settings.Current.PodDetachDrainMs),
                ConfigureOnConnect,
                () => TimeSpan.FromMilliseconds(settings.Current.PodBulkWriteTimeoutMs),
                () => TimeSpan.FromMilliseconds(settings.Current.PodBulkReplyTimeoutMs));
}

public sealed class AurisPairFactory(
    IOrchestratorInbox inbox,
    CompositeAudioEndpointProvider audioProvider,
    TimeProvider timeProvider,
    ISettingsManager settings,
    ITraceBroadcaster traceBroadcaster,
    ILoggerFactory loggerFactory)
{
    /// <param name="swallowStaleInput">True when this pair replaces a previous association of the same Pod (docs/service/03-macro-architecture.md §3.15).</param>
    public AurisPair Create(PodLink pod, Guid audioId, bool swallowStaleInput = false) =>
        new(
            pod,
            new AudioLink(audioId, audioProvider, loggerFactory.CreateLogger<AudioLink>()),
            inbox,
            timeProvider,
            () => TimeSpan.FromMilliseconds(settings.Current.ChangeTimeoutMs),
            loggerFactory.CreateLogger<AurisPair>(),
            // One tracer per pair, owning that pair's own seq and bracket counters (docs/service/20-trace-stream.md §20.3) — which is why they restart
            // for a rebuilt pair: it is a different pair instance, and its bracket ids are not the old one's.
            new PairTracer(pod.Serial, traceBroadcaster, timeProvider),
            swallowStaleInput);
}
