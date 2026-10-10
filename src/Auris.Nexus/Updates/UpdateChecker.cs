using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using Auris.Contracts.Pipe;
using PodBuildType = Auris.Contracts.Protocol.PodBuildType;
using PodBuildTypes = Auris.Contracts.Protocol.PodBuildTypes;
using Auris.Nexus.Client;
using Auris.Nexus.Firmware;
using Auris.Nexus.Resources;
using Auris.Nexus.Settings;
using Auris.Nexus.State;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Updates;

/// <summary>Where looking for updates stands.</summary>
public enum UpdateCheckState
{
    /// <summary>Nothing asked this run.</summary>
    NotChecked,
    Checking,

    /// <summary>The releases were read this run.</summary>
    Ready,

    /// <summary>No credential tried so far can read the repository: automatic checks stay quiet, a sign-in is offered where updates are shown.</summary>
    SignInRequired,

    /// <summary>GitHub could not be reached, or answered something unusable; <see cref="UpdateChecker.Error"/> says what.</summary>
    Failed,
}

/// <summary>What the checker needs to know about this build and this installation; the real one comes from <see cref="Current"/>.</summary>
public sealed record UpdateEnvironment(
    SemanticVersion CurrentVersion,
    InstalledAuris? Installed,
    bool DevChannel,
    Func<IReadOnlyList<LanguagePack>> InstalledPacks,
    int StringContract)
{
    public static UpdateEnvironment Current() => new(
        SemanticVersion.TryParse(Hosting.ProductInfo.Version, out var version) ? version : default,
        InstalledAuris.Find(),
        PodRelease.DevChannel,
        () => LanguagePack.Scan(LanguagePack.DirectoryHere).Usable,
        Resources.StringContract.Current);
}

/// <summary>
/// Finds the updates available to this Nexus (docs/nexus/11-updates.md §11): the Auris PC software, the installed
/// packages (language packs today) and Pod firmware, all from one read of the repository's releases.
///
/// When it asks GitHub — never on a timer (root CLAUDE.md §4.1):
/// <list type="bullet">
/// <item>at startup, once local settings are loaded, if the check interval (<see cref="LocalSettingsCatalog.UpdateCheckKey"/>)
/// has passed since the last successful check;</item>
/// <item>when a Pod connects or reports different firmware, if the interval has passed or the cache says it is behind;</item>
/// <item>when the network comes back after a check that failed for want of it;</item>
/// <item>on <see cref="CheckNowAsync"/> (Check now, a sign-in), whatever the interval.</item>
/// </list>
/// Between checks it works from <see cref="UpdateCache"/>. The cache may say "nothing new" by itself; when it says
/// "something new" — a newer app release, a newer pack, a Pod older than the latest firmware — that is confirmed online
/// before it is offered, so an offer is never older than this run. Offline, the cached offer stands (the download then
/// says it cannot reach GitHub). "Never" means no automatic check at all; only Check now asks.
///
/// Checks never block anything and fail quietly: a short timeout, the outcome logged and exposed as
/// <see cref="State"/>, never thrown. Written from pipe and pool threads, read from the renderer.
/// </summary>
public sealed class UpdateChecker : IDisposable
{
    /// <summary>A check that takes longer than this has failed: GitHub answers a releases list in well under a second.</summary>
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);

    private readonly GitHubSource _github;
    private readonly NexusState _state;
    private readonly LocalSettingsStore _settings;
    private readonly UpdateCache _cache;
    private readonly UpdateEnvironment _environment;
    private readonly TimeProvider _time;
    private readonly ILogger<UpdateChecker> _logger;
    private readonly Lock _gate = new();
    /// <summary>Each connected Pod's <see cref="Reported"/> firmware as last compared with the cache.</summary>
    private readonly Dictionary<string, string> _compared = new(StringComparer.OrdinalIgnoreCase);

    private UpdateCacheData _data;
    private Task? _running;
    private bool _started;
    private bool _checkedThisRun;
    private bool _lastAttemptFailed;

    public UpdateChecker(
        GitHubSource github,
        NexusState state,
        LocalSettingsStore settings,
        UpdateCache cache,
        UpdateEnvironment environment,
        TimeProvider time,
        ILogger<UpdateChecker> logger)
    {
        _github = github;
        _state = state;
        _settings = settings;
        _cache = cache;
        _environment = environment;
        _time = time;
        _logger = logger;
        _data = cache.Load();

        _state.Changed += OnStateChanged;
        _settings.Loaded += OnSettingsLoaded;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        if (_settings.IsLoaded)
        {
            OnSettingsLoaded();
        }

        OnStateChanged();
    }

    public event Action? Changed;

    public UpdateCheckState State { get; private set; } = UpdateCheckState.NotChecked;

    public string? Error { get; private set; }

    /// <summary>When releases were last read from GitHub successfully, this run or an earlier one.</summary>
    public DateTimeOffset? LastChecked
    {
        get
        {
            lock (_gate)
            {
                return _data.LastSuccessfulCheck;
            }
        }
    }

    /// <summary>The installation this Nexus belongs to, or null (a Debug build, an unzipped copy): only an installation can be updated.</summary>
    public InstalledAuris? Installed => _environment.Installed;

    /// <summary>The newer Auris release this installation can update to, or null.</summary>
    public AppRelease? AppUpdate
    {
        get
        {
            lock (_gate)
            {
                return Offerable ? NewerApp(_data) : null;
            }
        }
    }

    /// <summary>Newer versions of installed packages, or none.</summary>
    public IReadOnlyList<PackageUpdate> PackageUpdates
    {
        get
        {
            lock (_gate)
            {
                return Offerable ? NewerPackages(_data) : [];
            }
        }
    }

    /// <summary>Whether this is a Dev-Release Nexus, the only one that offers Dev-Release firmware (docs/nexus/11-updates.md §11).</summary>
    public bool DevChannel => _environment.DevChannel;

    /// <summary>
    /// The channel a Pod's firmware comes from (docs/root/05-interoperability.md §5.7): a Dev-Release Nexus keeps the build the Pod runs, a normal
    /// one offers normal firmware only. A Pod whose build is not known, or none at all, is Release.
    /// </summary>
    public bool DevChannelFor(PodInfo? pod) => _environment.DevChannel && PodBuildTypes.HasDevTools(pod?.BuildType ?? PodBuildType.Release);

    /// <summary>
    /// The latest Pod firmware release known for <paramref name="pod"/>'s channel, from this run's check or the cache: what a
    /// screen shows as "available". Showing it is fine before it is confirmed; offering it is not (<see cref="LatestPodFor"/>).
    /// </summary>
    public PodRelease? KnownLatestPodFor(PodInfo? pod)
    {
        lock (_gate)
        {
            return PodRelease.Latest(_data.Releases, DevChannelFor(pod));
        }
    }

    /// <summary>
    /// Every Pod firmware version of one channel a Pod can be created with, newest first, from this run's check or the
    /// cache (docs/root/05-interoperability.md §5.8): the Create Pod dialog shows the first and, on request, the rest. Only a Dev-Release Nexus
    /// has the Dev-Release channel.
    /// </summary>
    public IReadOnlyList<PodRelease> KnownCreatablePods(bool devChannel)
    {
        lock (_gate)
        {
            return PodRelease.Creatable(_data.Releases, devChannel && _environment.DevChannel);
        }
    }

    /// <summary>The latest Pod firmware release of <paramref name="pod"/>'s channel, once confirmed this run (or the cached one, offline); else null. What is offered.</summary>
    public PodRelease? LatestPodFor(PodInfo? pod)
    {
        lock (_gate)
        {
            return Offerable ? PodRelease.Latest(_data.Releases, DevChannelFor(pod)) : null;
        }
    }

    /// <summary>Whether what the cache holds may be offered: read this run, or the only thing to go on after a failed check.</summary>
    private bool Offerable => _checkedThisRun || _lastAttemptFailed;

    /// <summary>Reads the releases now, whatever the interval. A check already running is joined rather than doubled.</summary>
    public Task CheckNowAsync()
    {
        lock (_gate)
        {
            if (_running is { IsCompleted: false } running)
            {
                return running;
            }

            return _running = Task.Run(RunCheckAsync);
        }
    }

    /// <summary>The network is back: a check that failed for want of it is tried again.</summary>
    public void OnNetworkAvailable()
    {
        bool retry;
        lock (_gate)
        {
            retry = _lastAttemptFailed && Interval() != LocalSettingsCatalog.UpdateCheck.Never;
        }

        if (retry)
        {
            _logger.LogInformation("Network available again; retrying the update check");
            _ = CheckNowAsync();
        }
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable)
        {
            OnNetworkAvailable();
        }
    }

    private void OnSettingsLoaded()
    {
        bool check;
        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            check = Interval() != LocalSettingsCatalog.UpdateCheck.Never && (Due() || CacheShowsSomethingNew(_data));
        }

        if (check)
        {
            _ = CheckNowAsync();
        }
    }

    /// <summary>
    /// A connected Pod reporting firmware not yet compared — it has just arrived, or its handshake has just replaced the
    /// version last seen on it, which is what a reconnecting Pod carries until then. Checked when the interval has
    /// passed, or at once when the cache says it is behind, whether or not this run has checked already: the offer then
    /// follows what GitHub has now (docs/nexus/11-updates.md §11).
    /// </summary>
    private void OnStateChanged()
    {
        if (_state.ConnectionState != NexusConnectionState.Connected)
        {
            return;
        }

        bool check;
        lock (_gate)
        {
            var now = _state.Pods.Where(p => p.Connected).ToDictionary(p => p.Serial, Reported, StringComparer.OrdinalIgnoreCase);
            var arrived = _state.Pods
                .Where(p => p.Connected && !(_compared.TryGetValue(p.Serial, out var seen) && seen == now[p.Serial]))
                .ToList();
            _compared.Clear();
            foreach (var (serial, reported) in now)
            {
                _compared[serial] = reported;
            }

            check = arrived.Count > 0
                && Interval() != LocalSettingsCatalog.UpdateCheck.Never
                && (Due() || arrived.Any(p => IsBehind(p, PodRelease.Latest(_data.Releases, DevChannelFor(p)))));
        }

        if (check)
        {
            _ = CheckNowAsync();
        }
    }

    private async Task RunCheckAsync()
    {
        SetState(UpdateCheckState.Checking, null);
        using var timeout = new CancellationTokenSource(CheckTimeout);
        try
        {
            var releases = await _github.ListReleasesAsync(timeout.Token);
            if (releases is null)
            {
                SetState(UpdateCheckState.SignInRequired, null);
                return;
            }

            UpdateCacheData previous;
            lock (_gate)
            {
                previous = _data;
            }

            var data = new UpdateCacheData
            {
                LastSuccessfulCheck = _time.GetUtcNow(),
                Releases = Relevant(releases),
                Packages = await ReadPackagesAsync(releases, previous.Packages, timeout.Token),
            };
            _cache.Save(data);

            lock (_gate)
            {
                _data = data;
                _checkedThisRun = true;
                _lastAttemptFailed = false;
            }

            _logger.LogInformation(
                "Update check: app {App}, firmware {Pod} (Dev-Release {DevPod}), {Packages} package update(s)",
                NewerApp(data)?.Tag ?? "up to date",
                PodRelease.Latest(data.Releases, devChannel: false)?.Tag ?? "none",
                _environment.DevChannel ? PodRelease.Latest(data.Releases, devChannel: true)?.Tag ?? "none" : "-",
                NewerPackages(data).Count);
            SetState(UpdateCheckState.Ready, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            // Quiet by design: offline is a normal state for a PC, not an error to interrupt anyone with.
            _logger.LogInformation("Update check failed: {Reason}", ex.Message);
            lock (_gate)
            {
                _lastAttemptFailed = true;
            }

            SetState(UpdateCheckState.Failed, ex is TaskCanceledException ? "GitHub did not answer in time." : ex.Message);
        }
    }

    /// <summary>
    /// The packages index, when the <c>packages</c> release has one. Not being able to read it is not worth failing the
    /// whole check for: the previous index is kept.
    /// </summary>
    private async Task<PackageIndex?> ReadPackagesAsync(IReadOnlyList<GitHubRelease> releases, PackageIndex? previous, CancellationToken cancellationToken)
    {
        var asset = releases.FirstOrDefault(r => r.Tag == PackageIndex.ReleaseTag)?.Assets
            .FirstOrDefault(a => a.Name.Equals(PackageIndex.AssetName, StringComparison.OrdinalIgnoreCase));
        if (asset is null)
        {
            return null;
        }

        try
        {
            using var buffer = new MemoryStream();
            await _github.DownloadAsync(asset, buffer, cancellationToken);
            return PackageIndex.Parse(System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            _logger.LogInformation("Couldn't read the packages index: {Reason}", ex.Message);
            return previous;
        }
    }

    /// <summary>
    /// Only what updates and Pod creation are read from is cached: the newest app release of this installation's variant,
    /// every Pod release a Pod can be created with (the newest among them) in each channel this Nexus offers, the packages release.
    /// </summary>
    private List<GitHubRelease> Relevant(IReadOnlyList<GitHubRelease> releases)
    {
        var tags = new HashSet<string?>
        {
            _environment.Installed is { } installed ? AppRelease.Latest(releases, installed.Variant, _environment.DevChannel)?.Tag : null,
            PackageIndex.ReleaseTag,
        };
        tags.UnionWith(PodRelease.Creatable(releases, devChannel: false).Select(r => r.Tag));
        if (_environment.DevChannel)
        {
            tags.UnionWith(PodRelease.Creatable(releases, devChannel: true).Select(r => r.Tag));
        }

        return releases.Where(r => tags.Contains(r.Tag)).ToList();
    }

    private AppRelease? NewerApp(UpdateCacheData data) =>
        _environment.Installed is { } installed
        && AppRelease.Latest(data.Releases, installed.Variant, _environment.DevChannel) is { } latest
        && latest.Version > _environment.CurrentVersion
            ? latest
            : null;

    private IReadOnlyList<PackageUpdate> NewerPackages(UpdateCacheData data) =>
        _environment.Installed is { CanUpdatePackages: true } && data.Packages is { } index
            ? index.UpdatesFor(_environment.InstalledPacks(), _environment.StringContract)
            : [];

    private bool CacheShowsSomethingNew(UpdateCacheData data) =>
        NewerApp(data) is not null
        || NewerPackages(data).Count > 0
        || _state.Pods.Any(p => p.Connected && IsBehind(p, PodRelease.Latest(data.Releases, DevChannelFor(p))));

    /// <summary>What a Pod's comparison with the cache depends on: the firmware it reports, and whether it is in its loader.</summary>
    private static string Reported(PodInfo pod) => (pod.Status == PodStatus.InLoader ? "loader:" : "") + pod.FirmwareVersion;

    private static bool IsBehind(PodInfo pod, PodRelease? latest) =>
        latest is not null
        && (pod.Status == PodStatus.InLoader
            || (FirmwareVersion.TryParse(pod.FirmwareVersion, out var running) && latest.Version > running));

    private string Interval()
    {
        try
        {
            return _settings.Get(LocalSettingsCatalog.UpdateCheckKey);
        }
        catch (KeyNotFoundException)
        {
            return LocalSettingsCatalog.UpdateCheck.Daily;
        }
    }

    /// <summary>Whether the interval has passed since the last successful check ("every startup": not checked this run yet).</summary>
    private bool Due()
    {
        var period = Interval() switch
        {
            LocalSettingsCatalog.UpdateCheck.EveryStartup => TimeSpan.Zero,
            LocalSettingsCatalog.UpdateCheck.Weekly => TimeSpan.FromDays(7),
            LocalSettingsCatalog.UpdateCheck.Monthly => TimeSpan.FromDays(30),
            LocalSettingsCatalog.UpdateCheck.Never => TimeSpan.MaxValue,
            _ => TimeSpan.FromDays(1),
        };

        if (period == TimeSpan.MaxValue)
        {
            return false;
        }

        if (period == TimeSpan.Zero)
        {
            return !_checkedThisRun;
        }

        return _data.LastSuccessfulCheck is not { } last || _time.GetUtcNow() - last >= period;
    }

    private void SetState(UpdateCheckState state, string? error)
    {
        State = state;
        Error = error;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _state.Changed -= OnStateChanged;
        _settings.Loaded -= OnSettingsLoaded;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
    }
}
