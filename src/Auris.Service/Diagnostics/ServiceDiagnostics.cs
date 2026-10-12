using System.Collections.Concurrent;
using Auris.Contracts.Pipe;
using Auris.Service.Persistence;
using Auris.Service.Settings;

namespace Auris.Service.Diagnostics;

/// <summary>
/// Facts about the running service that nothing else keeps: whether each discovery source actually started, what
/// happened when persisted state was loaded, and which USB devices were looked at and refused
/// (docs/service/21-pipe-surface-audit.md §21).
///
/// Written from watcher, discovery and persistence threads and read from the Orchestrator's loop, so every field is
/// concurrency-safe on its own — this is a side channel for diagnostics, deliberately not part of the Device Registry's
/// single-threaded state (docs/service/04-concurrency.md §4).
/// </summary>
public sealed class ServiceDiagnostics(TimeProvider timeProvider, ISettingsManager? settings = null)
{
    /// <summary>
    /// Enough to see what was tried and rejected without becoming a log. A machine with many non-Auris USB devices
    /// would otherwise grow this without bound, and the oldest entries are the least interesting. A developer setting,
    /// read at each rejection; lowering it trims on the next one.
    /// </summary>
    private const int DefaultMaxRejectedDevices = 64;

    private int MaxRejectedDevices => settings?.Current.RejectedDevicesCapacity ?? DefaultMaxRejectedDevices;

    private readonly ConcurrentDictionary<(DiscoverySourceKind Kind, string Name), DiscoverySourceInfo> _sources = new();
    private readonly object _rejectedLock = new();
    private readonly Dictionary<string, RejectedDeviceInfo> _rejected = new(StringComparer.OrdinalIgnoreCase);

    private PersistenceLoadFacts _persistence = new(null, false, null);

    public DiscoverySourceInfo SourceStarted(DiscoverySourceKind kind, string name) =>
        SetSource(kind, name, DiscoverySourceState.Running, error: null);

    public DiscoverySourceInfo SourceFailed(DiscoverySourceKind kind, string name, string error) =>
        SetSource(kind, name, DiscoverySourceState.FailedToStart, error);

    /// <summary>A source that had started stopped reporting on its own (docs/service/21-pipe-surface-audit.md §21).</summary>
    public DiscoverySourceInfo SourceDied(DiscoverySourceKind kind, string name, string error) =>
        SetSource(kind, name, DiscoverySourceState.Died, error);

    private DiscoverySourceInfo SetSource(DiscoverySourceKind kind, string name, DiscoverySourceState state, string? error) =>
        _sources[(kind, name)] = new DiscoverySourceInfo(name, kind, state, error, timeProvider.GetUtcNow());

    /// <summary>
    /// What <see cref="IPersistenceManager.LoadAsync"/> found. <paramref name="quarantinePath"/> is the single most
    /// important one: without it a corrupt <c>state.json</c> and a fresh install look identical from the pipe.
    /// </summary>
    public void PersistenceLoaded(SchemaVersion? fileSchemaVersion, bool quarantined, string? quarantinePath) =>
        _persistence = new PersistenceLoadFacts(fileSchemaVersion, quarantined, quarantinePath);

    /// <summary>
    /// A USB device was seen and not surfaced as a Pod (docs/service/21-pipe-surface-audit.md §21). Repeats for the same interface path update the existing
    /// entry rather than adding another — a device that keeps re-arriving is one device, not a hundred.
    /// </summary>
    /// <summary>
    /// The refused-devices list changed (docs/service/21-pipe-surface-audit.md §21): an entry was added, updated or
    /// removed. Raised outside the lock, on the thread that changed it; the Pod Watcher turns it into a
    /// <c>rejected-changed</c> event so a client never has to re-ask <c>list-rejected</c> to stay current.
    /// </summary>
    public event Action? RejectedDevicesChanged;

    public void DeviceRejected(string path, RejectionCategory category, string reason)
    {
        RecordRejection(path, category, reason);
        RejectedDevicesChanged?.Invoke();
    }

    private void RecordRejection(string path, RejectionCategory category, string reason)
    {
        var now = timeProvider.GetUtcNow();
        lock (_rejectedLock)
        {
            _rejected[path] = _rejected.TryGetValue(path, out var existing)
                ? existing with { Category = category, Reason = reason, LastSeenUtc = now, Count = existing.Count + 1 }
                : new RejectedDeviceInfo(path, category, reason, now, now, 1);

            var capacity = MaxRejectedDevices;
            while (_rejected.Count > capacity)
            {
                var oldest = _rejected.Values.OrderBy(r => r.LastSeenUtc).First();
                _rejected.Remove(oldest.Path);
            }
        }
    }

    /// <summary>A device we had rejected turned out to be openable after all (a driver arriving late, a replug).</summary>
    public void DeviceAccepted(string path)
    {
        bool removed;
        lock (_rejectedLock)
        {
            removed = _rejected.Remove(path);
        }

        if (removed)
        {
            RejectedDevicesChanged?.Invoke();
        }
    }

    public DiscoverySourceInfo? Source(DiscoverySourceKind kind, string name) =>
        _sources.TryGetValue((kind, name), out var info) ? info : null;

    public IReadOnlyList<DiscoverySourceInfo> Sources() =>
        _sources.Values.OrderBy(s => s.Kind).ThenBy(s => s.Name, StringComparer.Ordinal).ToArray();

    public IReadOnlyList<RejectedDeviceInfo> RejectedDevices()
    {
        lock (_rejectedLock)
        {
            return _rejected.Values.OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    public PersistenceInfo Persistence(bool stateFileExists, bool dirty)
    {
        var facts = _persistence;
        return new PersistenceInfo(
            PersistedState.CurrentSchemaVersion.ToString(),
            facts.FileSchemaVersion?.ToString(),
            stateFileExists,
            facts.Quarantined,
            facts.QuarantinePath,
            dirty);
    }

    private readonly record struct PersistenceLoadFacts(SchemaVersion? FileSchemaVersion, bool Quarantined, string? QuarantinePath);
}
