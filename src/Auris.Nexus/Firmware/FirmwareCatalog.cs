using System.Net.Http;
using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.State;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Firmware;

/// <summary>Where looking for firmware stands.</summary>
public enum FirmwareCheckState
{
    /// <summary>Nothing asked yet.</summary>
    NotChecked,
    Checking,

    /// <summary>The releases were read; <see cref="FirmwareCatalog.Latest"/> is the newest of this channel, or null if there is none.</summary>
    Ready,

    /// <summary>No credential tried so far can read the repository: the automatic check stays quiet, the Firmware tab offers a sign-in.</summary>
    SignInRequired,

    /// <summary>GitHub could not be reached, or answered something unusable; <see cref="FirmwareCatalog.Error"/> says what.</summary>
    Failed,
}

/// <summary>
/// The Pod firmware available to this Nexus (src/Auris.Nexus/CLAUDE.md §11): the latest Pod release of its own channel,
/// and which Pods it is offered to. Looked up when Nexus starts and whenever a Pod connects while it is open — on the
/// state mirror's change, never on a timer (root CLAUDE.md §4.1).
///
/// No protocol-version matching: PC and Pod releases are not coupled, and compatibility comes from keeping both up to
/// date (root §5.7). Written from pipe threads and read from the renderer, so its state sits behind a lock.
/// </summary>
public sealed class FirmwareCatalog : IDisposable
{
    private readonly GitHubSource _github;
    private readonly NexusState _state;
    private readonly ILogger<FirmwareCatalog> _logger;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _connected = new(StringComparer.OrdinalIgnoreCase);
    private bool _started;
    private Task? _running;

    public FirmwareCatalog(GitHubSource github, NexusState state, ILogger<FirmwareCatalog> logger)
    {
        _github = github;
        _state = state;
        _logger = logger;

        _state.Changed += OnStateChanged;
        OnStateChanged(); // whatever is already known when this is first resolved
    }

    public event Action? Changed;

    public FirmwareCheckState CheckState { get; private set; } = FirmwareCheckState.NotChecked;

    public PodRelease? Latest { get; private set; }

    public string? Error { get; private set; }

    /// <summary>
    /// The release to offer this Pod, or null. Offered when it is newer than the firmware the Pod reports; to a Pod
    /// sitting in its loader whatever it reports, since nothing on it is running (Service §23.4).
    /// </summary>
    public PodRelease? OfferFor(PodInfo pod)
    {
        var latest = Latest;
        if (latest is null)
        {
            return null;
        }

        if (pod.Status == PodStatus.InLoader)
        {
            return latest;
        }

        return FirmwareVersion.TryParse(pod.FirmwareVersion, out var running) && latest.Version > running ? latest : null;
    }

    /// <summary>Looks the releases up again. A check already running is joined rather than doubled.</summary>
    public Task CheckAsync()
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

    private async Task RunCheckAsync()
    {
        Set(FirmwareCheckState.Checking, Latest, null);
        try
        {
            var releases = await _github.ListReleasesAsync();
            if (releases is null)
            {
                Set(FirmwareCheckState.SignInRequired, null, null);
                return;
            }

            var latest = PodRelease.Latest(releases, PodRelease.DevChannel);
            _logger.LogInformation("Latest Pod firmware release: {Tag}", latest?.Tag ?? "none");
            Set(FirmwareCheckState.Ready, latest, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
        {
            _logger.LogWarning(ex, "Couldn't look up Pod firmware releases");
            Set(FirmwareCheckState.Failed, Latest, ex.Message);
        }
    }

    private void Set(FirmwareCheckState state, PodRelease? latest, string? error)
    {
        CheckState = state;
        Latest = latest;
        Error = error;
        Changed?.Invoke();
    }

    /// <summary>
    /// The two triggers of §11: the first connection to Service (Nexus starting), and a Pod that was not connected and
    /// now is. Everything else — volume, mute, a rename — changes nothing here.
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
            check = !_started;
            _started = true;

            var now = _state.Pods.Where(p => p.Connected).Select(p => p.Serial).ToHashSet(StringComparer.OrdinalIgnoreCase);
            check |= now.Any(serial => !_connected.Contains(serial));
            _connected.Clear();
            _connected.UnionWith(now);
        }

        if (check)
        {
            _ = CheckAsync();
        }
    }

    public void Dispose() => _state.Changed -= OnStateChanged;
}
