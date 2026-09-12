using Auris.Service.Audio;
using Auris.Service.Hosting;
using Auris.Service.Pairing;
using Auris.Service.Pods;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auris.Service.Orchestration;

public sealed class PodLinkFactory(IOrchestratorInbox inbox, TimeProvider timeProvider, IOptions<AurisOptions> options, ILoggerFactory loggerFactory)
{
    public PodLink Create(string serial) =>
        new(serial, inbox, timeProvider, options.Value.Pod.HandshakeTimeout, loggerFactory.CreateLogger<PodLink>());
}

public sealed class AurisPairFactory(
    IOrchestratorInbox inbox,
    IAudioEndpointProvider audioProvider,
    TimeProvider timeProvider,
    IOptions<AurisOptions> options,
    ILoggerFactory loggerFactory)
{
    public AurisPair Create(PodLink pod, string endpointId) =>
        new(
            pod,
            new AudioLink(endpointId, audioProvider, loggerFactory.CreateLogger<AudioLink>()),
            inbox,
            timeProvider,
            options.Value.Pairing.GestureTimeout,
            loggerFactory.CreateLogger<AurisPair>());
}
