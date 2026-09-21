using Auris.Service.Audio;
using Auris.Service.Pairing;
using Auris.Service.Pods;
using Auris.Service.Settings;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Orchestration;

public sealed class PodLinkFactory(IOrchestratorInbox inbox, TimeProvider timeProvider, ILoggerFactory loggerFactory)
{
    public PodLink Create(string serial) =>
        new(serial, inbox, timeProvider, loggerFactory.CreateLogger<PodLink>());
}

public sealed class AurisPairFactory(
    IOrchestratorInbox inbox,
    CompositeAudioEndpointProvider audioProvider,
    TimeProvider timeProvider,
    ISettingsManager settings,
    ILoggerFactory loggerFactory)
{
    /// <param name="swallowStaleInput">True when this pair replaces a previous association of the same Pod (§3.15).</param>
    public AurisPair Create(PodLink pod, Guid audioId, bool swallowStaleInput = false) =>
        new(
            pod,
            new AudioLink(audioId, audioProvider, loggerFactory.CreateLogger<AudioLink>()),
            inbox,
            timeProvider,
            () => TimeSpan.FromMilliseconds(settings.Current.ChangeTimeoutMs),
            loggerFactory.CreateLogger<AurisPair>(),
            swallowStaleInput);
}
