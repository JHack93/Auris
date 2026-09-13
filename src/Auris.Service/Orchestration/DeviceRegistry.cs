using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Audio;
using Auris.Service.Persistence;
using Auris.Service.Pods;

namespace Auris.Service.Orchestration;

public sealed class PodEntry(PodLink link)
{
    public string Serial => Link.Serial;

    public PodLink Link { get; } = link;

    public string? Name { get; set; }

    public string? PairedEndpointId { get; set; }

    public PodSessionState SessionState { get; set; } = PodSessionState.Detached;

    public bool IsLive { get; set; }

    public ushort? ProtocolVersion { get; set; }

    public FirmwareVersion? FirmwareVersion { get; set; }

    /// <summary>Cache of the last state reported by the AurisPair, for queries only.</summary>
    public AudioState? LastAudioState { get; set; }

    public bool IsPresent => Link.IsAttached;

    /// <summary>§6.1 — any saved attribute makes the entity survive absence.</summary>
    public bool IsPersisted => Name is not null || PairedEndpointId is not null;
}

public sealed class AudioEntry(string endpointId, string friendlyName, AudioFlow flow)
{
    public string EndpointId { get; } = endpointId;

    public string FriendlyName { get; set; } = friendlyName;

    public AudioFlow Flow { get; set; } = flow;

    public string? Name { get; set; }

    public bool IsPresent { get; set; }
}

/// <summary>
/// Sub-module of the Orchestrator (src/Auris.Service/CLAUDE.md §3.1): the two sibling keyed collections of known
/// Pods and audio endpoints. Orchestrator-thread only. Every insertion is an idempotent upsert (§7 step 2).
/// </summary>
public sealed class DeviceRegistry(PodLinkFactory podLinkFactory)
{
    private readonly Dictionary<string, PodEntry> _pods = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AudioEntry> _audios = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<PodEntry> Pods => _pods.Values;

    public IReadOnlyCollection<AudioEntry> Audios => _audios.Values;

    /// <summary>Set whenever a persisted attribute changes; cleared by Event Publisher after saving.</summary>
    public bool IsDirty { get; set; }

    public bool TryGetPod(string serial, out PodEntry entry) => _pods.TryGetValue(serial, out entry!);

    public bool TryGetAudio(string endpointId, out AudioEntry entry) => _audios.TryGetValue(endpointId, out entry!);

    public PodEntry GetOrAddPod(string serial)
    {
        if (!_pods.TryGetValue(serial, out var entry))
        {
            entry = new PodEntry(podLinkFactory.Create(serial));
            _pods.Add(serial, entry);
        }

        return entry;
    }

    public AudioEntry UpsertPresentAudio(AudioEndpointInfo info)
    {
        if (_audios.TryGetValue(info.EndpointId, out var entry))
        {
            if (IsAudioPersisted(entry) && (entry.FriendlyName != info.FriendlyName || entry.Flow != info.Flow))
            {
                IsDirty = true;
            }

            entry.FriendlyName = info.FriendlyName;
            entry.Flow = info.Flow;
        }
        else
        {
            entry = new AudioEntry(info.EndpointId, info.FriendlyName, info.Flow);
            _audios.Add(info.EndpointId, entry);
        }

        entry.IsPresent = true;
        return entry;
    }

    public void RemovePod(string serial) => _pods.Remove(serial);

    public void RemoveAudio(string endpointId) => _audios.Remove(endpointId);

    public bool IsAudioPersisted(AudioEntry entry) =>
        entry.Name is not null || _pods.Values.Any(p => string.Equals(p.PairedEndpointId, entry.EndpointId, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<PodEntry> PodsPairedTo(string endpointId) =>
        _pods.Values.Where(p => string.Equals(p.PairedEndpointId, endpointId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Merges persisted entities into whatever live discovery already reported (either order is safe).</summary>
    public void ApplyPersisted(PersistedState state)
    {
        foreach (var audio in state.Audios)
        {
            if (!_audios.TryGetValue(audio.EndpointId, out var entry))
            {
                entry = new AudioEntry(audio.EndpointId, audio.FriendlyName, audio.Flow);
                _audios.Add(audio.EndpointId, entry);
            }

            entry.Name = audio.Name;
        }

        foreach (var pod in state.Pods)
        {
            var entry = GetOrAddPod(pod.Serial);
            entry.Name = pod.Name;
            entry.PairedEndpointId = pod.PairedEndpointId;

            if (pod.PairedEndpointId is not null && !_audios.ContainsKey(pod.PairedEndpointId))
            {
                _audios.Add(pod.PairedEndpointId, new AudioEntry(pod.PairedEndpointId, pod.PairedEndpointId, AudioFlow.Capture));
            }
        }
    }

    /// <summary>§6.1 — drops absent entities that carry nothing worth remembering. Returns what was removed.</summary>
    public (IReadOnlyList<string> Pods, IReadOnlyList<string> Audios) PruneEphemeral()
    {
        var pods = _pods.Values.Where(p => !p.IsPresent && !p.IsPersisted).Select(p => p.Serial).ToList();
        pods.ForEach(s => _pods.Remove(s));

        var audios = _audios.Values.Where(a => !a.IsPresent && !IsAudioPersisted(a)).Select(a => a.EndpointId).ToList();
        audios.ForEach(id => _audios.Remove(id));

        return (pods, audios);
    }

    public PersistedState ToPersistedState() =>
        new(
            PersistedState.CurrentSchemaVersion,
            _pods.Values.Where(p => p.IsPersisted).OrderBy(p => p.Serial, StringComparer.Ordinal)
                .Select(p => new PersistedPod(p.Serial, p.Name, p.PairedEndpointId)).ToArray(),
            _audios.Values.Where(IsAudioPersisted).OrderBy(a => a.EndpointId, StringComparer.OrdinalIgnoreCase)
                .Select(a => new PersistedAudio(a.EndpointId, a.FriendlyName, a.Flow, a.Name)).ToArray());

    public PodInfo ToInfo(PodEntry pod)
    {
        // §6.2: connectivity/handshake facts come from the PodLink session; Orphaned/Paired/PairedAudioUnavailable are
        // derived here from the association and the paired endpoint's presence, never stored on the link.
        var status = pod switch
        {
            { IsPresent: false } => PodStatus.Disconnected,
            { SessionState: PodSessionState.Incompatible } => PodStatus.Incompatible,
            { SessionState: PodSessionState.Warning } => PodStatus.Warning,
            { IsLive: false } => PodStatus.Handshaking,
            { PairedEndpointId: null } => PodStatus.Orphaned,
            _ when TryGetAudio(pod.PairedEndpointId!, out var audio) && audio.IsPresent => PodStatus.Paired,
            _ => PodStatus.PairedAudioUnavailable,
        };

        var audioState = status == PodStatus.Paired ? pod.LastAudioState : null;
        return new PodInfo(pod.Serial, pod.Name, status, pod.IsPresent, pod.ProtocolVersion, pod.FirmwareVersion?.ToString(),
            pod.PairedEndpointId, audioState?.Volume, audioState?.Muted);
    }

    public AudioInfo ToInfo(AudioEntry audio)
    {
        var pairedPods = PodsPairedTo(audio.EndpointId).ToArray();
        var status = audio switch
        {
            { IsPresent: false } => AudioStatus.Disconnected,
            _ when pairedPods.Any(p => p.IsLive) => AudioStatus.Active, // §6.3: the paired Pod's liveness, read through the pairing
            _ => AudioStatus.Idle,
        };

        var paired = pairedPods.Select(p => p.Serial).Order(StringComparer.Ordinal).ToArray();
        return new AudioInfo(audio.EndpointId, audio.FriendlyName, audio.Name, audio.Flow, status, audio.IsPresent, paired);
    }
}
