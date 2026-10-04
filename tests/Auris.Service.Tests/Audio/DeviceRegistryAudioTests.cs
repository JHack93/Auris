using Auris.Contracts.Pipe;
using Auris.Service.Audio;
using Auris.Service.Orchestration;
using Auris.Service.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Service.Tests.Audio;

/// <summary>docs/service/17-audio-endpoint-identity.md §17 as Device Registry applies it: binding, reconciliation, snapshot refresh.</summary>
public class DeviceRegistryAudioTests
{
    private const string CamSerial = @"USB\VID_046D&PID_0893\F2A37825";
    private const string Realtek = @"USB\VID_0B05&PID_1B7C\A&2648020B&0&16";

    private static readonly AudioEndpointSlot CamSlot = new(@"\global", 65537);

    private static DeviceRegistry CreateRegistry() =>
        new(new PodLinkFactory(new NullInbox(), TimeProvider.System, NullLoggerFactory.Instance), NullLogger<DeviceRegistry>.Instance);

    private static AudioEndpointInfo Endpoint(
        string id,
        string name = "Mic",
        string? hardware = CamSerial,
        Guid? container = null,
        AudioEndpointSlot? slot = null,
        AudioFlow flow = AudioFlow.Capture) =>
        new(id, $"{name} (Logitech StreamCam)", flow, hardware, container, name, "Logitech StreamCam", slot ?? CamSlot);

    private static PersistedAudio Saved(Guid id, string name = "Mic", string? hardware = CamSerial, AudioEndpointSlot? slot = null, AudioFlow flow = AudioFlow.Capture) =>
        new(id, $"{name} (Logitech StreamCam)", flow, null, hardware, null, name, "Logitech StreamCam", (slot ?? CamSlot).ToString());

    private static PersistedState Persisted(params PersistedAudio[] audios) =>
        new(PersistedState.CurrentSchemaVersion, audios.Select((a, i) => new PersistedPod($"POD-{i}", null, a.Id)).ToArray(), audios);

    [Fact]
    public void UnknownEndpoint_BecomesAnEphemeralEntity_ThatVanishesWithIt()
    {
        var registry = CreateRegistry();
        var (audio, absorptions) = registry.BindArrivedAudio(Endpoint("{raw-1}"));

        Assert.Empty(absorptions);
        Assert.True(audio.IsPresent);
        Assert.True(registry.TryResolveAudio("{raw-1}", out var byRaw));
        Assert.True(registry.TryResolveAudio(audio.Id.ToString(), out var byId));
        Assert.Same(audio, byRaw);
        Assert.Same(audio, byId);

        Assert.Same(audio, registry.UnbindAudio("{raw-1}").Entry);
        Assert.Equal([audio.Id], registry.PruneEphemeral().Audios);
        Assert.False(registry.IsDirty);
    }

    [Fact]
    public void RepeatedArrival_OfTheSameRawEndpoint_RefreshesInPlace()
    {
        var registry = CreateRegistry();
        var first = registry.BindArrivedAudio(Endpoint("{raw-1}")).Entry;
        var second = registry.BindArrivedAudio(Endpoint("{raw-1}", name: "Renamed")).Entry;

        Assert.Same(first, second);
        Assert.Single(registry.Audios);
        Assert.Equal("Renamed", second.Identity.EndpointName);
        Assert.Equal("Renamed", second.DisplayName);
    }

    [Fact]
    public void Restart_EndpointsReportedBeforePersistedStateLoads_AreAbsorbed_EvenIfRenamedMeanwhile()
    {
        var registry = CreateRegistry();
        var persistedId = Guid.NewGuid();
        var early = registry.BindArrivedAudio(Endpoint("{new-raw-id}", name: "Renamed in Windows")).Entry;

        var absorbed = Assert.Single(registry.ApplyPersisted(Persisted(Saved(persistedId))));

        Assert.Equal((early.Id, persistedId, AudioMatchTier.HardwareSerial), (absorbed.AbsorbedId, absorbed.Target.Id, absorbed.Tier));
        var audio = Assert.Single(registry.Audios);
        Assert.Equal("{new-raw-id}", audio.EndpointId);
        Assert.Equal("Renamed in Windows", audio.Identity.EndpointName); // snapshot follows what is observed now
        Assert.True(registry.IsDirty);
    }

    [Fact]
    public void SiblingEndpoints_OfOneCard_EachResolveToTheirOwnEntity_WhateverTheArrivalOrder()
    {
        var analog = Guid.NewGuid();
        var digital = Guid.NewGuid();
        var analogSlot = new AudioEndpointSlot(@"\waveout2", 65536);
        var digitalSlot = new AudioEndpointSlot(@"\waveout5", 65536);
        var state = Persisted(
            Saved(analog, "Altoparlanti", Realtek, analogSlot, AudioFlow.Render),
            Saved(digital, "Realtek Digital Output", Realtek, digitalSlot, AudioFlow.Render));
        var analogNow = Endpoint("{analog}", "Same name", Realtek, slot: analogSlot, flow: AudioFlow.Render);
        var digitalNow = Endpoint("{digital}", "Same name", Realtek, slot: digitalSlot, flow: AudioFlow.Render);

        foreach (var arrivals in new[] { new[] { digitalNow, analogNow }, [analogNow, digitalNow] })
        {
            var registry = CreateRegistry();
            registry.ApplyPersisted(state);
            foreach (var arrival in arrivals)
            {
                registry.BindArrivedAudio(arrival);
            }

            Assert.True(registry.TryGetAudioByEndpoint("{analog}", out var a));
            Assert.True(registry.TryGetAudioByEndpoint("{digital}", out var d));
            Assert.Equal((analog, digital), (a.Id, d.Id));
        }
    }

    [Fact]
    public void Departure_ThatLiftsAnAmbiguity_LetsTheRemainingEndpointResolve()
    {
        var registry = CreateRegistry();
        var persistedId = Guid.NewGuid();

        // Two new units of the same model present at startup: either could replace the absent one, so neither does.
        registry.BindArrivedAudio(Endpoint("{unit-a}", hardware: @"USB\VID_046D&PID_0893\AAA"));
        registry.BindArrivedAudio(Endpoint("{unit-b}", hardware: @"USB\VID_046D&PID_0893\BBB"));
        Assert.Empty(registry.ApplyPersisted(Persisted(Saved(persistedId, hardware: @"USB\VID_046D&PID_0893\GONE"))));

        var (_, absorptions) = registry.UnbindAudio("{unit-b}");

        var absorbed = Assert.Single(absorptions);
        Assert.Equal((persistedId, AudioMatchTier.Model), (absorbed.Target.Id, absorbed.Tier));
        Assert.Equal("{unit-a}", absorbed.Target.EndpointId);
    }

    [Fact]
    public void APresentUnitAlreadyBoundToItsOwnEntity_DoesNotBlockAReplacementOfAnother()
    {
        var registry = CreateRegistry();
        var kept = Guid.NewGuid();
        var gone = Guid.NewGuid();
        registry.ApplyPersisted(Persisted(Saved(kept, hardware: @"USB\VID_046D&PID_0893\KEEP"), Saved(gone, hardware: @"USB\VID_046D&PID_0893\GONE")));
        Assert.Equal(kept, registry.BindArrivedAudio(Endpoint("{keep}", hardware: @"USB\VID_046D&PID_0893\KEEP")).Entry.Id);

        Assert.Equal(gone, registry.BindArrivedAudio(Endpoint("{new}", hardware: @"USB\VID_046D&PID_0893\NEW")).Entry.Id);
    }

    [Fact]
    public void Rename_RefreshesThePersistedSnapshot_ButAMissingValueNeverErasesAKnownOne()
    {
        var registry = CreateRegistry();
        var persistedId = Guid.NewGuid();
        var container = Guid.NewGuid();
        registry.ApplyPersisted(Persisted(Saved(persistedId) with { ContainerId = container }));
        registry.BindArrivedAudio(Endpoint("{raw}", container: container));
        registry.IsDirty = false;

        var renamed = registry.BindArrivedAudio(Endpoint("{raw}", name: "Studio Mic", container: null)).Entry;

        Assert.Equal(persistedId, renamed.Id);
        Assert.Equal("Studio Mic", renamed.Identity.EndpointName);
        Assert.Equal(container, renamed.Identity.ContainerId);
        Assert.True(registry.IsDirty);
        var saved = Assert.Single(registry.ToPersistedState().Audios);
        Assert.Equal(("Studio Mic", (Guid?)container, CamSlot.ToString()), (saved.EndpointName, saved.ContainerId, saved.Slot));
    }

    [Fact]
    public void EphemeralRename_DoesNotDirtyPersistence()
    {
        var registry = CreateRegistry();
        registry.BindArrivedAudio(Endpoint("{raw}"));
        registry.BindArrivedAudio(Endpoint("{raw}", name: "Other"));
        Assert.False(registry.IsDirty);
    }

    private sealed class NullInbox : IOrchestratorInbox
    {
        public bool Post(OrchestratorMessage message) => true;
    }
}
