using System.Net.Http;
using Auris.Contracts.Firmware;
using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.State;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Firmware;

/// <summary>Nexus's own part of an update, before Service takes it over.</summary>
public enum FirmwareJobStage
{
    Downloading,
    Verifying,

    /// <summary>Handing the staged file to Service, which checks it before answering.</summary>
    Starting,
    Failed,
}

/// <summary>
/// Where Nexus's part of one Pod's update stands. A failure carries a resource key and, where there is one, the
/// underlying message as it came (docs/nexus/09-localization.md §9: text is stored as keys so a language change re-renders it).
/// </summary>
public sealed record FirmwareJob(FirmwareJobStage Stage, string Version, string? ErrorKey = null, string? ErrorDetail = null);

/// <summary>
/// Runs the part of a firmware update that is Nexus's (docs/nexus/11-updates.md §11, docs/root/05-interoperability.md §5.7): find the
/// release, download it, check it against the published checksums, stage it where Service reads it, and ask Service to
/// update the Pod. From Service's answer on, the update reports itself (<c>firmware-update-changed</c>, the Pod's
/// status) and this class has nothing left to track. Nexus never touches the Pod (docs/root/05-interoperability.md §5.1).
/// </summary>
public sealed class FirmwareUpdateCoordinator : IDisposable
{
    private readonly NexusClient _client;
    private readonly NexusState _state;
    private readonly FirmwareCatalog _catalog;
    private readonly GitHubSource _github;
    private readonly ILogger<FirmwareUpdateCoordinator> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, FirmwareJob> _jobs = new(StringComparer.OrdinalIgnoreCase);
    private Task? _sweep;

    public FirmwareUpdateCoordinator(
        NexusClient client,
        NexusState state,
        FirmwareCatalog catalog,
        GitHubSource github,
        ILogger<FirmwareUpdateCoordinator> logger)
    {
        _client = client;
        _state = state;
        _catalog = catalog;
        _github = github;
        _logger = logger;

        _state.Changed += OnStateChanged;
        OnStateChanged();
    }

    public event Action? Changed;

    public FirmwareJob? JobFor(string serial)
    {
        lock (_gate)
        {
            return _jobs.GetValueOrDefault(serial);
        }
    }

    /// <summary>
    /// Updates a Pod to the release offered to it — or, when nothing is offered any more (a retry after a failure the
    /// Pod survived on its old firmware still is offered; a Pod already on it is not), to the latest release.
    /// </summary>
    public async Task UpdateAsync(string serial)
    {
        var pod = _state.FindPod(serial);
        var release = (pod is null ? null : _catalog.OfferFor(pod) ?? _catalog.RecoveryFor(pod)) ?? _catalog.LatestFor(pod);
        if (release is null)
        {
            Fail(serial, "", "Firmware_ErrorNoRelease");
            return;
        }

        await RunReleaseAsync(serial, release, _client.UpdateFirmwareAsync);
    }

    /// <summary>
    /// Creates a Pod from a board detected by this connection's session (docs/root/05-interoperability.md §5.8): the same download, checksum and
    /// staging as an update, then <c>setup-pod</c>. From Service's answer on, it reports itself like an update.
    /// </summary>
    public Task SetupAsync(string serial, PodRelease release) => RunReleaseAsync(serial, release, _client.SetupPodAsync);

    private async Task RunReleaseAsync(string serial, PodRelease release, Func<string, string, string, CancellationToken, Task<FirmwareUpdateInfo>> start)
    {
        if (!TryBegin(serial, release.Version.ToString()))
        {
            return;
        }

        string? partial = null;
        string? target = null;
        try
        {
            var folder = await StagingFolderAsync();
            (partial, target) = FirmwareStaging.NewPaths(folder);

            using var sums = new MemoryStream();
            await _github.DownloadAsync(release.Sums, sums);
            await using (var file = File.Create(partial))
            {
                await _github.DownloadAsync(release.Image, file);
            }

            Set(serial, new FirmwareJob(FirmwareJobStage.Verifying, release.Version.ToString()));
            await FirmwareStaging.VerifyAsync(partial, System.Text.Encoding.UTF8.GetString(sums.ToArray()), release.Image.Name);
            File.Move(partial, target);
            _logger.LogInformation("Staged {Image} for Pod {Serial} as {Path}", release.Image.Name, serial, target);

            await StartAsync(serial, target, release.Version.ToString(), start);
        }
        catch (FirmwareChecksumException ex)
        {
            Fail(serial, release.Version.ToString(), "Firmware_ErrorChecksum", ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Fail(serial, release.Version.ToString(), "Firmware_ErrorDownload", ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail(serial, release.Version.ToString(), "Firmware_ErrorStaging", ex.Message);
        }
        catch (Exception ex) when (ex is NexusCommandException or NexusConnectionLostException or InvalidOperationException)
        {
            Fail(serial, release.Version.ToString(), "Firmware_ErrorRefused", (ex as NexusCommandException)?.ServiceMessage ?? ex.Message);
        }
        finally
        {
            // Service has read the image by the time it answers, accepted or not, so nothing needs it any more.
            DeleteStaged(partial);
            DeleteStaged(target);
        }
    }

#if AURIS_DEV_TOOLS
    /// <summary>
    /// Dev-Release only (docs/nexus/11-updates.md §11): installs a local <c>.uf2</c>, for trying a build before it is published. Its version is
    /// read from the image with the parser Service then checks it with, so a local build needs no naming convention.
    /// </summary>
    public Task InstallFileAsync(string serial, string path) => RunFileAsync(serial, path, _client.UpdateFirmwareAsync);

    /// <summary>Dev-Release only: creates a Pod from a local <c>.uf2</c>, as <see cref="InstallFileAsync"/> updates one.</summary>
    public Task SetupFromFileAsync(string serial, string path) => RunFileAsync(serial, path, _client.SetupPodAsync);

    private async Task RunFileAsync(string serial, string path, Func<string, string, string, CancellationToken, Task<FirmwareUpdateInfo>> start)
    {
        string version;
        try
        {
            version = FirmwareImage.ReadVersion(path);
        }
        catch (FirmwareImageException ex)
        {
            Fail(serial, "", "Firmware_ErrorFile", ex.Message);
            return;
        }

        if (!TryBegin(serial, version))
        {
            return;
        }

        string? target = null;
        try
        {
            (_, target) = FirmwareStaging.NewPaths(await StagingFolderAsync());
            File.Copy(path, target);
            _logger.LogInformation("Staged {Source} for Pod {Serial} as {Path}", path, serial, target);
            await StartAsync(serial, target, version, start);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail(serial, version, "Firmware_ErrorStaging", ex.Message);
        }
        catch (Exception ex) when (ex is NexusCommandException or NexusConnectionLostException or InvalidOperationException)
        {
            Fail(serial, version, "Firmware_ErrorRefused", (ex as NexusCommandException)?.ServiceMessage ?? ex.Message);
        }
        finally
        {
            DeleteStaged(target);
        }
    }
#endif

    /// <summary>Stops an update that is waiting for the user's BOOT + RESET. The outcome arrives as <c>firmware-update-changed</c>.</summary>
    public async Task CancelAsync(string serial)
    {
        try
        {
            await _client.CancelFirmwareUpdateAsync(serial);
        }
        catch (Exception ex) when (ex is NexusCommandException or NexusConnectionLostException)
        {
            _logger.LogWarning(ex, "Cancelling the firmware update of Pod {Serial} failed", serial);
        }
    }

    /// <summary>Forgets a failure Nexus reported, once the user has moved on from it.</summary>
    public void Dismiss(string serial)
    {
        bool removed;
        lock (_gate)
        {
            removed = _jobs.TryGetValue(serial, out var job) && job.Stage == FirmwareJobStage.Failed && _jobs.Remove(serial);
        }

        if (removed)
        {
            Changed?.Invoke();
        }
    }

    private async Task StartAsync(string serial, string path, string version, Func<string, string, string, CancellationToken, Task<FirmwareUpdateInfo>> start)
    {
        Set(serial, new FirmwareJob(FirmwareJobStage.Starting, version));
        var first = await start(serial, path, version, CancellationToken.None);
        _logger.LogInformation("Firmware of Pod {Serial} to {Version} started ({Phase})", serial, version, first.Phase);

        // Service owns the update from here; its answer is the first state, and every later one is pushed.
        _state.ApplyFirmwareUpdate(first);
        Remove(serial);
    }

    /// <summary>
    /// The folder to stage into, once this run's sweep is over — so the sweep can never take a file staged by an
    /// update started the moment Nexus connected.
    /// </summary>
    private async Task<string> StagingFolderAsync()
    {
        Task? sweep;
        lock (_gate)
        {
            sweep = _sweep;
        }

        if (sweep is not null)
        {
            await sweep;
        }

        return await FolderAsync();
    }

    /// <summary>The data directory of the Service Nexus is connected to, which is what makes the folder follow the connection.</summary>
    private async Task<string> FolderAsync()
    {
        var environment = await _client.DescribeEnvironmentAsync();
        var folder = FirmwareStaging.Folder(environment.DataDirectory);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// Once per run, on the first connection to Service: clears what an earlier run left in the staging folder — a
    /// download interrupted by a crash, or anything from before staged files were deleted after use. It runs before
    /// this run can have staged anything, and the folder's ACL keeps it to this user's own files.
    /// </summary>
    private void OnStateChanged()
    {
        if (_state.ConnectionState != NexusConnectionState.Connected)
        {
            return;
        }

        lock (_gate)
        {
            _sweep ??= Task.Run(SweepAsync);
        }
    }

    private async Task SweepAsync()
    {
        try
        {
            var removed = FirmwareStaging.Sweep(await FolderAsync());
            if (removed > 0)
            {
                _logger.LogInformation("Removed {Count} leftover file(s) from the firmware staging folder", removed);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NexusCommandException or NexusConnectionLostException or InvalidOperationException)
        {
            // Never fatal, and never passed on to the update that waits for it: the next run tries again.
            _logger.LogWarning(ex, "Couldn't clear the firmware staging folder");
        }
    }

    private void DeleteStaged(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the next run's sweep.
            _logger.LogWarning(ex, "Couldn't delete staged firmware {Path}", path);
        }
    }

    /// <summary>One update per Pod at a time: a second press while one is being prepared does nothing.</summary>
    private bool TryBegin(string serial, string version)
    {
        lock (_gate)
        {
            if (_jobs.TryGetValue(serial, out var job) && job.Stage != FirmwareJobStage.Failed)
            {
                return false;
            }

            _jobs[serial] = new FirmwareJob(FirmwareJobStage.Downloading, version);
        }

        Changed?.Invoke();
        return true;
    }

    private void Fail(string serial, string version, string key, string? detail = null)
    {
        _logger.LogWarning("Firmware update of Pod {Serial} not started: {Key} {Detail}", serial, key, detail);
        Set(serial, new FirmwareJob(FirmwareJobStage.Failed, version, key, detail));
    }

    private void Set(string serial, FirmwareJob job)
    {
        lock (_gate)
        {
            _jobs[serial] = job;
        }

        Changed?.Invoke();
    }

    public void Dispose() => _state.Changed -= OnStateChanged;

    private void Remove(string serial)
    {
        lock (_gate)
        {
            _jobs.Remove(serial);
        }

        Changed?.Invoke();
    }
}
