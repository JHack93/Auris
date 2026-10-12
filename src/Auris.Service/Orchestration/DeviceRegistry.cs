using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Audio;
using Auris.Service.Persistence;
using Auris.Service.Pods;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Orchestration;

public sealed class PodEntry(PodLink link)
{
    public string Serial => Link.Serial;

    public PodLink Link { get; } = link;

    public string? Name { get; set; }

    public Guid? PairedAudioId { get; set; }

    public PodSessionState SessionState { get; set; } = PodSessionState.Detached;

    public bool IsLive { get; set; }

    public ushort? ProtocolVersion { get; set; }

    public FirmwareVersion? FirmwareVersion { get; set; }

    /// <summary>
    /// The build of the firmware last seen on this Pod: from its Handshake, or from the image in its loader. Kept across
    /// disconnections, since the firmware on the board changes only when it is written; null until first seen this run.
    /// Gates the developer commands that reach the Pod (docs/root/05-interoperability.md §5.7).
    /// </summary>
    public PodBuildType? BuildType { get; set; }

    /// <summary>
    /// Why the session is in the state it is, as PodLink reported it (docs/service/21-pipe-surface-audit.md §21): "protocol v3, expected v1", "no Handshake
    /// within 00:00:05", "malformed Handshake (4 bytes)". Null for the states that explain themselves. Kept because
    /// the alternative — a Pod shown as <c>warning</c> with the reason available only in the log file — is the single
    /// worst blind spot for anyone driving the service through the pipe.
    /// </summary>
    public string? StatusDetail { get; set; }

    /// <summary>Cache of the last state reported by the AurisPair, for queries only.</summary>
    public AudioState? LastAudioState { get; set; }

    /// <summary>
    /// The timing overrides saved for this Pod (docs/service/19-per-pod-overrides.md §19), or null when it runs on its own firmware defaults — which is
    /// the normal case and what a Pod nobody has tuned looks like forever.
    /// </summary>
    public PodTunables? Tunables { get; set; }

    /// <summary>
    /// The Pod's whole tunables table as its last echo reported it this session (docs/root/05-interoperability.md §5.3), by contract key; null
    /// until a transfer is answered, and after the session ends — the Pod holds overrides in RAM only.
    /// </summary>
    public IReadOnlyDictionary<TunableKey, long>? AdoptedTunables { get; private set; }

    /// <summary>The last transfer was answered <see cref="BulkStatus.Ok"/> and nothing has been saved since.</summary>
    public bool TunablesDelivered { get; set; }

    /// <summary>Why the last transfer did not deliver, or what the Pod skipped; null when it went through cleanly.</summary>
    public string? TunablesDetail { get; private set; }

    public void ApplyTunablesTransfer(BulkStatus? status, TunablesEcho? echo, string? detail)
    {
        if (echo is not null)
        {
            AdoptedTunables = echo.Values
                .Where(e => Enum.IsDefined((TunableKey)e.Key))
                .ToDictionary(e => (TunableKey)e.Key, e => e.Value);
        }

        TunablesDelivered = status == BulkStatus.Ok;
        TunablesDetail = status switch
        {
            null => detail,
            BulkStatus.Ok when echo is { Rejected.Count: > 0 } => $"the Pod skipped {echo.Rejected.Count} entries",
            BulkStatus.Ok => null,
            _ => $"the Pod refused the set: {status}",
        };
    }

    public void ClearTunablesTransfer()
    {
        AdoptedTunables = null;
        TunablesDelivered = false;
        TunablesDetail = null;
    }

    /// <summary>
    /// The phase of the firmware update running on this Pod (docs/service/23-pod-firmware-update.md §23.6), null when none is. While set, the Pod leaving USB
    /// and its loader arriving are the update going as planned, not a disconnect.
    /// </summary>
    public FirmwareUpdatePhase? UpdatePhase { get; set; }

    /// <summary>
    /// The Pod's boot ROM loader is present and its flash holds an Auris image (docs/service/23-pod-firmware-update.md §23.4): with no update running,
    /// Nexus offers to reinstall it. A loader with no Auris image leaves the Pod disconnected: the board may be another device now.
    /// </summary>
    public bool InLoader { get; set; }

    /// <summary>
    /// The Pod has handshaken with this PC (docs/service/06-entity-lifecycle.md §6.1): saved from then on, configured or not, until Forget.
    /// </summary>
    public bool IsRegistered { get; set; }

    /// <summary>A fresh transport whose first handshake reply registers the Pod again (cleared once it has).</summary>
    public bool AwaitsRegistration { get; set; }

    /// <summary>Kept in the registry while absent even if nothing about it is saved: an update or a loader still needs it.</summary>
    public bool IsHeldByFirmwareUpdate => UpdatePhase is not null || InLoader;

    public bool IsPresent => Link.IsAttached;

    /// <summary>docs/service/06-entity-lifecycle.md §6.1 — a Pod is saved from its first handshake; any saved attribute also keeps it.</summary>
    public bool IsPersisted => IsRegistered || Name is not null || PairedAudioId is not null || Tunables is not null;
}

/// <summary>
/// One audio entity (docs/service/17-audio-endpoint-identity.md §17.1): a Service-generated ID, the identity snapshot it was last seen with, and — while present —
/// the raw Core Audio endpoint it currently resolves to.
/// </summary>
public sealed class AudioEntry(Guid id, AudioIdentitySnapshot identity)
{
    public Guid Id { get; } = id;

    /// <summary>Live, session-scoped binding; null while absent. Never persisted.</summary>
    public string? EndpointId { get; set; }

    public bool IsPresent => EndpointId is not null;

    public AudioIdentitySnapshot Identity { get; set; } = identity;

    public string FriendlyName => Identity.FriendlyName;

    public AudioFlow Flow => Identity.Flow;

    public string? Name { get; set; }

    /// <summary>What a user reads as the endpoint's name: a saved Auris name, else the endpoint half of the Windows name.</summary>
    public string DisplayName => Name ?? Identity.EndpointName ?? FriendlyName;
}

/// <summary>An ephemeral entity that turned out to be a persisted one (docs/service/17-audio-endpoint-identity.md §17.2): its ID no longer exists.</summary>
public readonly record struct AudioAbsorption(Guid AbsorbedId, AudioEntry Target, AudioMatchTier Tier);

/// <summary>
/// Sub-module of the Orchestrator (docs/service/03-macro-architecture.md §3.1): the two sibling keyed collections of known
/// Pods and audio entities. Orchestrator-thread only. Every insertion is an idempotent upsert (docs/service/07-startup.md §7 step 2).
/// </summary>
public sealed class DeviceRegistry(PodLinkFactory podLinkFactory, ILogger<DeviceRegistry> logger)
{
    private readonly Dictionary<string, PodEntry> _pods = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, AudioEntry> _audios = [];
    private readonly Dictionary<string, AudioEntry> _audiosByEndpoint = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<PodEntry> Pods => _pods.Values;

    public IReadOnlyCollection<AudioEntry> Audios => _audios.Values;

    /// <summary>Set whenever a persisted attribute changes; cleared by Event Publisher after saving.</summary>
    public bool IsDirty { get; set; }

    public bool TryGetPod(string serial, out PodEntry entry) => _pods.TryGetValue(serial, out entry!);

    public bool TryGetAudio(Guid id, out AudioEntry entry) => _audios.TryGetValue(id, out entry!);

    public bool TryGetAudioByEndpoint(string endpointId, out AudioEntry entry) => _audiosByEndpoint.TryGetValue(endpointId, out entry!);

    /// <summary>Resolves a command argument: the Service audio ID, or the raw endpoint ID a present entity is bound to.</summary>
    public bool TryResolveAudio(string reference, out AudioEntry entry) =>
        Guid.TryParse(reference, out var id) ? TryGetAudio(id, out entry) : TryGetAudioByEndpoint(reference, out entry);

    public PodEntry GetOrAddPod(string serial)
    {
        if (!_pods.TryGetValue(serial, out var entry))
        {
            entry = new PodEntry(podLinkFactory.Create(serial));
            _pods.Add(serial, entry);
        }

        return entry;
    }

    /// <summary>
    /// A present endpoint was reported, for the first time or again with changed metadata (a rename included, docs/service/17-audio-endpoint-identity.md §17.4).
    /// Already bound: its snapshot is refreshed. Otherwise it becomes an ephemeral entity, and the whole set is reconciled
    /// with persisted entities (docs/service/17-audio-endpoint-identity.md §17.2). Returns the entity the endpoint is now bound to, and every absorption that happened.
    /// </summary>
    public (AudioEntry Entry, IReadOnlyList<AudioAbsorption> Absorptions) BindArrivedAudio(AudioEndpointInfo info)
    {
        var observed = AudioIdentitySnapshot.From(info);
        if (_audiosByEndpoint.TryGetValue(info.EndpointId, out var bound))
        {
            Refresh(bound, observed);
            return (bound, []);
        }

        var entry = new AudioEntry(Guid.NewGuid(), observed);
        _audios.Add(entry.Id, entry);
        Bind(entry, info.EndpointId);

        var absorptions = Reconcile();
        return (_audiosByEndpoint[info.EndpointId], absorptions);
    }

    /// <summary>
    /// A present endpoint departed. Returns the entity it was bound to, if any. Its absence can lift an ambiguity for the
    /// endpoints still present, so the set is reconciled again.
    /// </summary>
    public (AudioEntry? Entry, IReadOnlyList<AudioAbsorption> Absorptions) UnbindAudio(string endpointId)
    {
        if (!_audiosByEndpoint.Remove(endpointId, out var entry))
        {
            return (null, []);
        }

        entry.EndpointId = null;
        return (entry, Reconcile());
    }

    public void RemovePod(string serial) => _pods.Remove(serial);

    public bool IsAudioPersisted(AudioEntry entry) => entry.Name is not null || _pods.Values.Any(p => p.PairedAudioId == entry.Id);

    public IEnumerable<PodEntry> PodsPairedTo(Guid audioId) => _pods.Values.Where(p => p.PairedAudioId == audioId);

    /// <summary>
    /// docs/service/07-startup.md §7 step 3: merges persisted entities into whatever live discovery already reported. Endpoints that arrived before
    /// persisted state was known were created as ephemeral entities; each one that now resolves to a persisted entity is
    /// absorbed into it.
    /// </summary>
    public IReadOnlyList<AudioAbsorption> ApplyPersisted(PersistedState state)
    {
        foreach (var audio in state.Audios)
        {
            if (!_audios.ContainsKey(audio.Id))
            {
                var slot = AudioEndpointSlot.TryParse(audio.Slot, out var parsed) ? parsed : (AudioEndpointSlot?)null;
                var identity = new AudioIdentitySnapshot(
                    audio.FriendlyName, audio.Flow, audio.HardwareInstanceId, audio.ContainerId, audio.EndpointName, audio.AdapterName, slot, audio.FormFactor);
                _audios.Add(audio.Id, new AudioEntry(audio.Id, identity) { Name = audio.Name });
            }
        }

        foreach (var pod in state.Pods)
        {
            var entry = GetOrAddPod(pod.Serial);
            entry.IsRegistered = true;
            entry.Name = pod.Name;
            entry.PairedAudioId = pod.PairedAudioId;
            entry.Tunables = pod.Tunables is { IsEmpty: false } tunables ? tunables : null;

            if (pod.PairedAudioId is { } audioId && !_audios.ContainsKey(audioId))
            {
                logger.LogWarning("Pod {Serial} is paired with unknown audio {AudioId}; keeping the association", pod.Serial, audioId);
                _audios.Add(audioId, new AudioEntry(audioId, new AudioIdentitySnapshot(audioId.ToString(), AudioFlow.Capture, null, null)));
            }
        }

        return Reconcile();
    }

    /// <summary>docs/service/06-entity-lifecycle.md §6.1 — drops absent entities that carry nothing worth remembering. Returns what was removed.</summary>
    public (IReadOnlyList<string> Pods, IReadOnlyList<Guid> Audios) PruneEphemeral()
    {
        var pods = _pods.Values.Where(p => !p.IsPresent && !p.IsPersisted && !p.IsHeldByFirmwareUpdate).Select(p => p.Serial).ToList();
        pods.ForEach(s => _pods.Remove(s));

        var audios = _audios.Values.Where(a => !a.IsPresent && !IsAudioPersisted(a)).Select(a => a.Id).ToList();
        audios.ForEach(id => _audios.Remove(id));

        return (pods, audios);
    }

#if AURIS_DEV_TOOLS
    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21 <c>reload-state</c>: drops every attribute that lives in <c>state.json</c>, so re-applying the file is a
    /// genuine reload rather than a merge — an association removed from the file on disk must actually disappear.
    /// Live facts (a Pod's transport, an endpoint's binding) are untouched: they are not what the file describes.
    /// </summary>
    public void ClearPersistedAttributes()
    {
        foreach (var pod in _pods.Values)
        {
            pod.IsRegistered = false;
            pod.Name = null;
            pod.PairedAudioId = null;
            pod.Tunables = null;
            pod.LastAudioState = null;
        }

        foreach (var audio in _audios.Values)
        {
            audio.Name = null;
        }
    }
#endif

    public PersistedState ToPersistedState() =>
        new(
            PersistedState.CurrentSchemaVersion,
            _pods.Values.Where(p => p.IsPersisted).OrderBy(p => p.Serial, StringComparer.Ordinal)
                .Select(p => new PersistedPod(p.Serial, p.Name, p.PairedAudioId, p.Tunables)).ToArray(),
            _audios.Values.Where(IsAudioPersisted).OrderBy(a => a.Id)
                .Select(a => new PersistedAudio(
                    a.Id, a.FriendlyName, a.Flow, a.Name, a.Identity.HardwareInstanceId, a.Identity.ContainerId,
                    a.Identity.EndpointName, a.Identity.AdapterName, a.Identity.Slot?.ToString(), a.Identity.FormFactor))
                .ToArray());

    public PodInfo ToInfo(PodEntry pod)
    {
        // docs/service/06-entity-lifecycle.md §6.2: connectivity/handshake facts come from the PodLink session; Orphaned/Paired/PairedAudioUnavailable are
        // derived here from the association and the paired endpoint's presence, never stored on the link.
        var status = pod switch
        {
            // docs/service/23-pod-firmware-update.md §23.6: an update owns the Pod's status for its duration — its leaving USB is part of the plan.
            { UpdatePhase: FirmwareUpdatePhase.WaitingForLoader } => PodStatus.WaitingForLoader,
            { UpdatePhase: not null } => PodStatus.Updating,
            { InLoader: true } => PodStatus.InLoader,
            { IsPresent: false } => PodStatus.Disconnected,
            { SessionState: PodSessionState.Incompatible } => PodStatus.Incompatible,
            { SessionState: PodSessionState.Warning } => PodStatus.Warning,
            { IsLive: false } => PodStatus.Handshaking,
            { PairedAudioId: null } => PodStatus.Orphaned,
            _ when TryGetAudio(pod.PairedAudioId!.Value, out var audio) && audio.IsPresent => PodStatus.Paired,
            _ => PodStatus.PairedAudioUnavailable,
        };

        var audioState = status == PodStatus.Paired ? pod.LastAudioState : null;
        return new PodInfo(pod.Serial, pod.Name, status, pod.IsPresent, pod.ProtocolVersion, pod.FirmwareVersion?.ToString(),
            pod.PairedAudioId?.ToString(), audioState?.Volume, audioState?.Muted, pod.StatusDetail, pod.BuildType);
    }

    public AudioInfo ToInfo(AudioEntry audio)
    {
        var pairedPods = PodsPairedTo(audio.Id).ToArray();
        var status = audio switch
        {
            { IsPresent: false } => AudioStatus.Disconnected,
            _ when pairedPods.Any(p => p.IsLive) => AudioStatus.Active, // docs/service/06-entity-lifecycle.md §6.3: the paired Pod's liveness, read through the pairing
            _ => AudioStatus.Idle,
        };

        var paired = pairedPods.Select(p => p.Serial).Order(StringComparer.Ordinal).ToArray();
        var identity = audio.Identity;
        return new AudioInfo(audio.Id.ToString(), audio.EndpointId, audio.FriendlyName, identity.EndpointName, identity.AdapterName, audio.Name,
            audio.Flow, status, audio.IsPresent, paired, identity.HardwareInstanceId, identity.ContainerId?.ToString(), identity.Slot?.ToString(),
            identity.FormFactor);
    }

    /// <summary>
    /// Runs the docs/service/17-audio-endpoint-identity.md §17.2 cascade over every present ephemeral entity against every absent persisted one, and absorbs each
    /// match: the persisted entity takes over the live binding and the observed snapshot, the ephemeral one ceases to exist.
    /// An ephemeral entity carries nothing saved (docs/service/06-entity-lifecycle.md §6.1) — no pairing, no name — so absorbing it loses nothing, whenever it
    /// happens.
    /// </summary>
    private IReadOnlyList<AudioAbsorption> Reconcile()
    {
        var ephemeral = _audios.Values.Where(a => a.IsPresent && !IsAudioPersisted(a)).Select(a => (a, a.Identity)).ToArray();
        var candidates = _audios.Values.Where(a => !a.IsPresent && IsAudioPersisted(a)).Select(a => (a, a.Identity)).ToArray();
        if (ephemeral.Length == 0 || candidates.Length == 0)
        {
            return [];
        }

        var absorptions = new List<AudioAbsorption>();
        foreach (var (live, persisted, tier) in AudioIdentityMatcher.Resolve(ephemeral, candidates))
        {
            var endpointId = live.EndpointId!;
            logger.LogInformation("Audio endpoint {EndpointId} resolved to known audio {AudioId} by {Tier}", endpointId, persisted.Id, tier);
            _audiosByEndpoint.Remove(endpointId);
            _audios.Remove(live.Id);
            Bind(persisted, endpointId);
            Refresh(persisted, live.Identity);
            absorptions.Add(new AudioAbsorption(live.Id, persisted, tier));
        }

        return absorptions;
    }

    private void Bind(AudioEntry entry, string endpointId)
    {
        entry.EndpointId = endpointId;
        _audiosByEndpoint[endpointId] = entry;
    }

    /// <summary>
    /// docs/service/17-audio-endpoint-identity.md §17.2: a snapshot follows what is observed, so legitimate drift doesn't erode future matches. A value that could not be
    /// read this time keeps the last known one rather than erasing it.
    /// </summary>
    private void Refresh(AudioEntry entry, AudioIdentitySnapshot observed)
    {
        var known = entry.Identity;
        var refreshed = new AudioIdentitySnapshot(
            observed.FriendlyName,
            observed.Flow,
            observed.HardwareInstanceId ?? known.HardwareInstanceId,
            observed.ContainerId ?? known.ContainerId,
            observed.EndpointName ?? known.EndpointName,
            observed.AdapterName ?? known.AdapterName,
            observed.Slot ?? known.Slot,
            observed.FormFactor ?? known.FormFactor);

        if (refreshed == entry.Identity)
        {
            return;
        }

        entry.Identity = refreshed;
        if (IsAudioPersisted(entry))
        {
            IsDirty = true;
        }
    }
}
