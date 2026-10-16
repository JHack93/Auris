using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.State;

/// <summary>
/// Nexus's in-memory mirror of Service-owned state — a view, never a second source of truth (root CLAUDE.md §4.2).
/// It is filled by <see cref="NexusClient.Hydrated"/> and kept current only by pushed events (root CLAUDE.md §4.1): nothing
/// here ever re-queries on a timer, and nothing here decides anything a screen could not read off Service directly.
/// </summary>
public sealed class NexusState : IDisposable
{
    private readonly NexusClient _client;
    private readonly ILogger<NexusState> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, PodInfo> _pods = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AudioInfo> _audio = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PairStateInfo> _pairs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SettingInfo> _serviceSettings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DiscoverySourceInfo> _sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FirmwareUpdateInfo> _updates = new(StringComparer.OrdinalIgnoreCase);

    public NexusState(NexusClient client, ILogger<NexusState> logger)
    {
        _client = client;
        _logger = logger;

        _client.Hydrated += OnHydrated;
        _client.ServiceStatusChanged += OnServiceStatusChanged;
        _client.PodChanged += OnPodChanged;
        _client.PodRemoved += OnPodRemoved;
        _client.AudioChanged += OnAudioChanged;
        _client.AudioRemoved += OnAudioRemoved;
        _client.PairChanged += OnPairChanged;
        _client.SettingChanged += OnSettingChanged;
        _client.SourceHealthChanged += OnSourceHealthChanged;
        _client.FirmwareUpdateChanged += ApplyFirmwareUpdate;
        _client.ConnectionStateChanged += _ => Changed?.Invoke();
    }

    /// <summary>
    /// Raised after any mutation, coarse on purpose: a desktop app with a handful of Pods gains nothing from
    /// per-entity change notifications, and one signal is what a Blazor <c>StateHasChanged</c> wants anyway.
    /// </summary>
    public event Action? Changed;

    public NexusConnectionState ConnectionState => _client.State;

    /// <summary>Why Service is refusing this session, while it is (docs/service/10-security.md §10.1).</summary>
    public ConnectionRejectedInfo? ConnectionRejection => _client.Rejection;

    public ServiceStatusInfo? ServiceStatus { get; private set; }

    public IReadOnlyList<PodInfo> Pods => Snapshot(_pods);

    public IReadOnlyList<AudioInfo> Audio => Snapshot(_audio);

    public IReadOnlyList<SettingInfo> ServiceSettings => Snapshot(_serviceSettings);

    /// <summary>Service's discovery sources and whether each is running (docs/nexus/05-screens.md §5.9), from <c>health</c> and <c>source-health-changed</c>.</summary>
    public IReadOnlyList<DiscoverySourceInfo> Sources => Snapshot(_sources);

    /// <summary>Pods with a live PodLink — the Dashboard's subject (docs/nexus/05-screens.md §5.1); a <c>Disconnected</c> Pod is registry-only.</summary>
    public IReadOnlyList<PodInfo> LivePods => Pods.Where(p => p.Status != PodStatus.Disconnected).ToList();

    public PodInfo? FindPod(string serial)
    {
        lock (_gate)
        {
            return _pods.GetValueOrDefault(serial);
        }
    }

    public AudioInfo? FindAudio(string audioId)
    {
        lock (_gate)
        {
            return _audio.GetValueOrDefault(audioId);
        }
    }

    /// <summary>
    /// The live volume/mute behind the device-preview container (docs/nexus/08-theming.md §8.6), which reads <see cref="PairStateInfo"/> and
    /// never <see cref="PodInfo"/> — the latter carries no authoritative value for it.
    /// </summary>
    public PairStateInfo? FindPair(string serial)
    {
        lock (_gate)
        {
            return _pairs.GetValueOrDefault(serial);
        }
    }

    /// <summary>
    /// The last <c>firmware-update-changed</c> Service pushed for this Pod (docs/nexus/11-updates.md §11): the update in progress, or how the last
    /// one ended. A reconnect replaces it with the updates still running (<c>list-firmware-updates</c>): how one ended while
    /// disconnected is not kept, since the Pod's own status and firmware version already say it.
    /// </summary>
    public FirmwareUpdateInfo? FindFirmwareUpdate(string serial)
    {
        lock (_gate)
        {
            return _updates.GetValueOrDefault(serial);
        }
    }

    /// <summary>An update's state, pushed or returned by the <c>update-firmware</c> this instance sent.</summary>
    public void ApplyFirmwareUpdate(FirmwareUpdateInfo update) => Upsert(_updates, update.Serial, update);

    /// <summary>The Pod currently claiming an endpoint, for docs/nexus/06-pairing-ux.md §6's "in use" flag and the steal it orchestrates.</summary>
    public string? OwnerOf(string audioId)
    {
        lock (_gate)
        {
            return _audio.TryGetValue(audioId, out var audio) ? audio.PairedSerials.FirstOrDefault() : null;
        }
    }

    /// <summary>
    /// Writes one pair's freshly-pulled state into the mirror, or drops it when a Pod no longer has a pair at all.
    /// This is the hydration half of <c>pair-status</c> (docs/nexus/04-communication.md §4): the event stream reports the next change and never
    /// the current value, so a pairing that has just been made or broken needs one explicit pull to be visible.
    /// </summary>
    public void ApplyPair(string serial, PairStateInfo? pair)
    {
        lock (_gate)
        {
            if (pair is null)
            {
                _pairs.Remove(serial);
            }
            else
            {
                _pairs[pair.Serial] = pair;
            }
        }

        Changed?.Invoke();
    }

    public void Apply(NexusSnapshot snapshot)
    {
        lock (_gate)
        {
            ServiceStatus = snapshot.Status;

            // Replaced wholesale, not merged: a snapshot arrives exactly when what was missed is unknowable (docs/nexus/04-communication.md §4).
            _pods.Clear();
            foreach (var pod in snapshot.Pods)
            {
                _pods[pod.Serial] = pod;
            }

            _audio.Clear();
            foreach (var audio in snapshot.Audio)
            {
                _audio[audio.Id] = audio;
            }

            _pairs.Clear();
            foreach (var pair in snapshot.Pairs)
            {
                _pairs[pair.Serial] = pair;
            }

            _sources.Clear();
            foreach (var source in snapshot.Sources)
            {
                _sources[SourceKey(source)] = source;
            }

            _updates.Clear();
            foreach (var update in snapshot.FirmwareUpdates)
            {
                _updates[update.Serial] = update;
            }
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Service settings are not part of the hydration snapshot. They are fetched at startup and after every reconnect
    /// (a pending restart must be visible without opening Settings, and must clear once Service has restarted — which
    /// is itself a reconnect), when the Settings screen opens, and kept current by <c>setting-changed</c> in between.
    /// </summary>
    public async Task LoadServiceSettingsAsync(CancellationToken cancellationToken = default)
    {
        var settings = await _client.GetSettingsAsync(cancellationToken);
        lock (_gate)
        {
            _serviceSettings.Clear();
            foreach (var setting in settings)
            {
                _serviceSettings[setting.Key] = setting;
            }
        }

        Changed?.Invoke();
    }

    private void OnHydrated(NexusSnapshot snapshot)
    {
        Apply(snapshot);
        _ = Task.Run(RefreshServiceSettingsAsync);
    }

    /// <summary>Never throws: a catalog that cannot be fetched right now keeps the last one, and the next event or reconnect retries.</summary>
    public async Task RefreshServiceSettingsAsync()
    {
        try
        {
            await LoadServiceSettingsAsync();
        }
        catch (Exception ex) when (ex is NexusCommandException or IOException or TimeoutException or OperationCanceledException or InvalidOperationException)
        {
            _logger.LogDebug(ex, "Couldn't refresh Service's settings catalog");
        }
    }

    private void OnServiceStatusChanged(ServiceStatusInfo status)
    {
        ServiceStatus = status;
        Changed?.Invoke();
    }

    private void OnPodChanged(PodInfo pod) => Upsert(_pods, pod.Serial, pod);

    private void OnPodRemoved(string serial)
    {
        lock (_gate)
        {
            _pods.Remove(serial);
            _pairs.Remove(serial);
        }

        Changed?.Invoke();
    }

    private void OnAudioChanged(AudioInfo audio) => Upsert(_audio, audio.Id, audio);

    private void OnAudioRemoved(string audioId) => Remove(_audio, audioId);

    private void OnPairChanged(PairStateInfo pair) => Upsert(_pairs, pair.Serial, pair);

    private void OnSettingChanged(SettingInfo setting) => Upsert(_serviceSettings, setting.Key, setting);

    private void OnSourceHealthChanged(DiscoverySourceInfo source) => Upsert(_sources, SourceKey(source), source);

    /// <summary>A source's name is unique only within its kind: a Pod source and an audio source may both be "simulation".</summary>
    private static string SourceKey(DiscoverySourceInfo source) => $"{source.Kind}/{source.Name}";

    /// <summary>A setting as Service returned it from a command this instance sent — the same upsert its push will repeat.</summary>
    public void ApplySetting(SettingInfo setting) => Upsert(_serviceSettings, setting.Key, setting);

    private void Upsert<T>(Dictionary<string, T> map, string key, T value)
    {
        lock (_gate)
        {
            map[key] = value;
        }

        Changed?.Invoke();
    }

    private void Remove<T>(Dictionary<string, T> map, string key)
    {
        lock (_gate)
        {
            map.Remove(key);
        }

        Changed?.Invoke();
    }

    private List<T> Snapshot<T>(Dictionary<string, T> map)
    {
        lock (_gate)
        {
            return [.. map.Values];
        }
    }

    public void Dispose()
    {
        _client.Hydrated -= OnHydrated;
        _client.ServiceStatusChanged -= OnServiceStatusChanged;
        _client.PodChanged -= OnPodChanged;
        _client.PodRemoved -= OnPodRemoved;
        _client.AudioChanged -= OnAudioChanged;
        _client.AudioRemoved -= OnAudioRemoved;
        _client.PairChanged -= OnPairChanged;
        _client.SettingChanged -= OnSettingChanged;
        _client.SourceHealthChanged -= OnSourceHealthChanged;
        _client.FirmwareUpdateChanged -= ApplyFirmwareUpdate;
        _logger.LogDebug("State mirror detached from the pipe client");
    }
}
