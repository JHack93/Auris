using Auris.Service.Audio;
using Auris.Service.Hosting;
using Auris.Service.Pairing;
using Auris.Service.Pods;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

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
    IOptions<AurisOptions> options,
    ILoggerFactory loggerFactory)
{
    public AurisPair Create(PodLink pod, Guid audioId) =>
        new(
            pod,
            new AudioLink(audioId, audioProvider, loggerFactory.CreateLogger<AudioLink>()),
            inbox,
            timeProvider,
            options.Value.Pairing.ChangeTimeout,
            loggerFactory.CreateLogger<AurisPair>());
}
