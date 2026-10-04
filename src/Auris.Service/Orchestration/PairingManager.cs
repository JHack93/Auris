using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Diagnostics;
using Auris.Service.Hosting;
using Auris.Service.Pairing;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Orchestration;

/// <summary>
/// Factory and tracker of AurisPair instances (docs/service/03-macro-architecture.md §3.1). Cross-references entries that
/// already exist in Device Registry; never creates Pod/Audio entries. A pair lives as long as its association —
/// when a side disappears it is suspended (told via availability), not destroyed. Orchestrator-thread only.
/// </summary>
public sealed class PairingManager(DeviceRegistry registry, AurisPairFactory factory, TraceSubscriptions traceSubscriptions, ILogger<PairingManager> logger)
{
    private readonly Dictionary<string, AurisPair> _pairs = new(StringComparer.Ordinal);

    public int Count => _pairs.Count;

    public bool TryGet(string serial, out AurisPair pair) => _pairs.TryGetValue(serial, out pair!);

    /// <summary>Associates and creates the runtime pair, replacing any previous association of the Pod.</summary>
    public async ValueTask<AurisPair> PairAsync(PodEntry pod, AudioEntry audio)
    {
        var replacing = pod.PairedAudioId is not null;
        await DestroyAsync(pod);

        // docs/service/03-macro-architecture.md §3.15: re-pointing a live Pod at another endpoint starts by telling it that it is, for this instant, paired
        // with nothing. Sent here — after the old pair is gone and before the new one exists, so no StateSync can race
        // it — and it does three things nothing else can. The Pod hides its controls rather than showing the old card's
        // values while driving the new one; it force-closes any bracket in flight instead of leaving one open across
        // the change (docs/pod/02-usb-transport.md §2.7); and because the bracket is then closed, the new endpoint's values
        // land on arrival rather than being filtered out as a mid-gesture echo (docs/service/16-pod-protocol.md §16.6) and waiting for a resync.
        if (replacing && pod.IsLive)
        {
            pod.Link.TrySend(new StateSync { Flags = StateSyncFlags.None });
        }

        pod.PairedAudioId = audio.Id;
        registry.IsDirty = true;

        var pair = Create(pod, audio, swallowStaleInput: replacing);
        logger.LogInformation("Paired Pod {Serial} with audio {AudioId} ({FriendlyName})", pod.Serial, audio.Id, audio.FriendlyName);
        return pair;
    }

    public async ValueTask UnpairAsync(PodEntry pod)
    {
        if (pod.PairedAudioId is null)
        {
            return;
        }

        await DestroyAsync(pod);
        logger.LogInformation("Unpaired Pod {Serial} from audio {AudioId}", pod.Serial, pod.PairedAudioId);
        pod.PairedAudioId = null;
        pod.LastAudioState = null;
        registry.IsDirty = true;
    }

    /// <summary>Bootstrap step 3 (docs/service/07-startup.md §7): reconstruct runtime pairs for every persisted association.</summary>
    public void RebuildFromRegistry()
    {
        foreach (var pod in registry.Pods)
        {
            if (pod.PairedAudioId is { } audioId && !_pairs.ContainsKey(pod.Serial) && registry.TryGetAudio(audioId, out var audio))
            {
                Create(pod, audio);
            }
        }
    }

    /// <summary>Pushes current liveness of both sides into the pair (or sends the orphan state to a live unpaired Pod).</summary>
    public void RefreshAvailability(PodEntry pod)
    {
        if (_pairs.TryGetValue(pod.Serial, out var pair) && registry.TryGetAudio(pair.AudioId, out var audio))
        {
            pair.UpdateAvailability(pod.IsLive, audio.EndpointId, new AudioIdentity(audio.DisplayName, audio.Flow));
        }
        else if (pod.IsLive)
        {
            pod.Link.TrySend(new StateSync { Flags = StateSyncFlags.None }); // docs/service/06-entity-lifecycle.md §6.5: "you are orphaned"
        }
    }

    /// <summary>
    /// docs/service/16-pod-protocol.md §16.7: tells a live Pod its own saved name, empty when it has none so the Pod shows its default. Called ahead of
    /// <see cref="RefreshAvailability"/> wherever both apply: this is queued on the link directly, whereas the pair
    /// sends AudioName and StateSync from its own mailbox afterwards, so the Pod learns its name first.
    /// </summary>
    public void SendPodName(PodEntry pod)
    {
        if (pod.IsLive)
        {
            pod.Link.TrySend(new PodName { Name = PodNameText.FromString(pod.Name ?? string.Empty) });
        }
    }

    public async ValueTask DisposeAllAsync()
    {
        foreach (var pod in registry.Pods)
        {
            await DestroyAsync(pod);
        }
    }

    /// <summary>Pushes each pair the level its subscribers ask for (docs/service/20-trace-stream.md §20.4). Called when a subscription changes.</summary>
    public void RefreshTraceLevels()
    {
        foreach (var (serial, pair) in _pairs)
        {
            pair.SetTraceLevel(traceSubscriptions.EffectiveLevel(serial));
        }
    }

    /// <summary>docs/service/20-trace-stream.md §20.1: tells a pair which pipe command is about to affect it. No-op when the Pod is not paired.</summary>
    [System.Diagnostics.Conditional("AURIS_DEV_TOOLS")]
    public void NoteCommand(string serial, string verb, string? detail = null)
    {
        if (_pairs.TryGetValue(serial, out var pair))
        {
            pair.NoteCommand(verb, detail);
        }
    }

    /// <summary>docs/service/20-trace-stream.md §20.1: the same, for a command that affects every pair at once.</summary>
    [System.Diagnostics.Conditional("AURIS_DEV_TOOLS")]
    public void NoteCommandToAll(string verb, string? detail = null)
    {
        foreach (var pair in _pairs.Values)
        {
            pair.NoteCommand(verb, detail);
        }
    }

    private AurisPair Create(PodEntry pod, AudioEntry audio, bool swallowStaleInput = false)
    {
        var pair = factory.Create(pod.Link, audio.Id, swallowStaleInput);
        _pairs.Add(pod.Serial, pair);
        pod.Link.SetInputSink(pair);

        // docs/service/20-trace-stream.md §20.4: a `trace --all`, or a subscription armed before this Pod was paired, applies to the pair the moment
        // it exists — which is what makes it possible to watch a re-pair from the very first frame.
        var level = traceSubscriptions.EffectiveLevel(pod.Serial);
        if (level != TraceLevel.Off)
        {
            pair.SetTraceLevel(level);
        }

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

/// <summary>Isolated conflict-decision logic for associations (docs/service/03-macro-architecture.md §3.1).</summary>
public sealed class AssociationArbiter(DeviceRegistry registry)
{
    public bool TryApprove(PodEntry pod, AudioEntry audio, out string? rejection)
    {
        var claimant = registry.PodsPairedTo(audio.Id).FirstOrDefault(p => p.Serial != pod.Serial);
        if (claimant is not null)
        {
            rejection = $"Audio {audio.Id} ({audio.FriendlyName}) is already paired with Pod {claimant.Serial} (an endpoint can only be paired with one Pod at a time).";
            return false;
        }

        rejection = null;
        return true;
    }
}
