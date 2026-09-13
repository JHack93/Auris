using Auris.Contracts.Protocol;
using Auris.Service.Hosting;
using Auris.Service.Pairing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auris.Service.Orchestration;

/// <summary>
/// Factory and tracker of AurisPair instances (src/Auris.Service/CLAUDE.md §3.1). Cross-references entries that
/// already exist in Device Registry; never creates Pod/Audio entries. A pair lives as long as its association —
/// when a side disappears it is suspended (told via availability), not destroyed. Orchestrator-thread only.
/// </summary>
public sealed class PairingManager(DeviceRegistry registry, AurisPairFactory factory, ILogger<PairingManager> logger)
{
    private readonly Dictionary<string, AurisPair> _pairs = new(StringComparer.Ordinal);

    public int Count => _pairs.Count;

    public bool TryGet(string serial, out AurisPair pair) => _pairs.TryGetValue(serial, out pair!);

    /// <summary>Associates and creates the runtime pair, replacing any previous association of the Pod.</summary>
    public async ValueTask<AurisPair> PairAsync(PodEntry pod, AudioEntry audio)
    {
        await DestroyAsync(pod);

        pod.PairedEndpointId = audio.EndpointId;
        registry.IsDirty = true;

        var pair = Create(pod, audio);
        logger.LogInformation("Paired Pod {Serial} with audio endpoint {EndpointId}", pod.Serial, audio.EndpointId);
        return pair;
    }

    public async ValueTask UnpairAsync(PodEntry pod)
    {
        if (pod.PairedEndpointId is null)
        {
            return;
        }

        await DestroyAsync(pod);
        logger.LogInformation("Unpaired Pod {Serial} from audio endpoint {EndpointId}", pod.Serial, pod.PairedEndpointId);
        pod.PairedEndpointId = null;
        pod.LastAudioState = null;
        registry.IsDirty = true;
    }

    /// <summary>Bootstrap step 3 (§7): reconstruct runtime pairs for every persisted association.</summary>
    public void RebuildFromRegistry()
    {
        foreach (var pod in registry.Pods)
        {
            if (pod.PairedEndpointId is not null && !_pairs.ContainsKey(pod.Serial) && registry.TryGetAudio(pod.PairedEndpointId, out var audio))
            {
                Create(pod, audio);
            }
        }
    }

    /// <summary>Pushes current liveness of both sides into the pair (or sends the orphan state to a live unpaired Pod).</summary>
    public void RefreshAvailability(PodEntry pod)
    {
        if (_pairs.TryGetValue(pod.Serial, out var pair) && registry.TryGetAudio(pair.EndpointId, out var audio))
        {
            pair.UpdateAvailability(pod.IsLive, audio.IsPresent, new AudioIdentity(audio.Name ?? audio.FriendlyName, audio.Flow));
        }
        else if (pod.IsLive)
        {
            pod.Link.TrySend(new StateSync { Flags = StateSyncFlags.None }); // §6.5: "you are orphaned"
        }
    }

    public async ValueTask DisposeAllAsync()
    {
        foreach (var pod in registry.Pods)
        {
            await DestroyAsync(pod);
        }
    }

    private AurisPair Create(PodEntry pod, AudioEntry audio)
    {
        var pair = factory.Create(pod.Link, audio.EndpointId);
        _pairs.Add(pod.Serial, pair);
        pod.Link.SetInputSink(pair);
        return pair;
    }

    private async ValueTask DestroyAsync(PodEntry pod)
    {
        if (_pairs.Remove(pod.Serial, out var pair))
        {
            pod.Link.SetInputSink(null);
            await pair.DisposeAsync();
        }
    }
}

/// <summary>Isolated conflict-decision logic for associations (§3.1).</summary>
public sealed class AssociationArbiter(DeviceRegistry registry, IOptions<AurisOptions> options)
{
    public bool TryApprove(PodEntry pod, AudioEntry audio, out string? rejection)
    {
        if (options.Value.Pairing.ExclusiveEndpoints)
        {
            var claimant = registry.PodsPairedTo(audio.EndpointId).FirstOrDefault(p => p.Serial != pod.Serial);
            if (claimant is not null)
            {
                rejection = $"Audio endpoint {audio.EndpointId} is already paired with Pod {claimant.Serial} (exclusive endpoints policy).";
                return false;
            }
        }

        rejection = null;
        return true;
    }
}
