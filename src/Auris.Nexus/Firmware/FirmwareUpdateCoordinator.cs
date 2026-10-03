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
/// underlying message as it came (§9: text is stored as keys so a language change re-renders it).
/// </summary>
public sealed record FirmwareJob(FirmwareJobStage Stage, string Version, string? ErrorKey = null, string? ErrorDetail = null);

/// <summary>
/// Runs the part of a firmware update that is Nexus's (src/Auris.Nexus/CLAUDE.md §11, root CLAUDE.md §5.7): find the
/// release, download it, check it against the published checksums, stage it where Service reads it, and ask Service to
/// update the Pod. From Service's answer on, the update reports itself (<c>firmware-update-changed</c>, the Pod's
/// status) and this class has nothing left to track. Nexus never touches the Pod (root §5.1).
/// </summary>
public sealed class FirmwareUpdateCoordinator
{
    private readonly NexusClient _client;
    private readonly NexusState _state;
    private readonly FirmwareCatalog _catalog;
    private readonly GitHubSource _github;
    private readonly ILogger<FirmwareUpdateCoordinator> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, FirmwareJob> _jobs = new(StringComparer.OrdinalIgnoreCase);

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
        var release = (pod is null ? null : _catalog.OfferFor(pod)) ?? _catalog.Latest;
        if (release is null)
        {
            Fail(serial, "", "Firmware_ErrorNoRelease");
            return;
        }

        if (!TryBegin(serial, release.Version.ToString()))
        {
            return;
        }

        try
        {
            var folder = await StagingFolderAsync();
            var target = Path.Combine(folder, release.Image.Name);
            var partial = target + ".part";

            using var sums = new MemoryStream();
            await _github.DownloadAsync(release.Sums, sums);
            await using (var file = File.Create(partial))
            {
                await _github.DownloadAsync(release.Image, file);
            }

            Set(serial, new FirmwareJob(FirmwareJobStage.Verifying, release.Version.ToString()));
            await FirmwareStaging.VerifyAsync(partial, System.Text.Encoding.UTF8.GetString(sums.ToArray()), release.Image.Name);
            File.Move(partial, target, overwrite: true);

            await StartAsync(serial, target, release.Version.ToString());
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
    }

#if AURIS_DEV_TOOLS
    /// <summary>
    /// Dev-Release only (§11): installs a local <c>.uf2</c>, for trying a build before it is published. Its version is
    /// read from the image with the parser Service then checks it with, so a local build needs no naming convention.
    /// </summary>
    public async Task InstallFileAsync(string serial, string path)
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

        try
        {
            var target = Path.Combine(await StagingFolderAsync(), "local-" + Path.GetFileName(path));
            File.Copy(path, target, overwrite: true);
            await StartAsync(serial, target, version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail(serial, version, "Firmware_ErrorStaging", ex.Message);
        }
        catch (Exception ex) when (ex is NexusCommandException or NexusConnectionLostException or InvalidOperationException)
        {
            Fail(serial, version, "Firmware_ErrorRefused", (ex as NexusCommandException)?.ServiceMessage ?? ex.Message);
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

    private async Task StartAsync(string serial, string path, string version)
    {
        Set(serial, new FirmwareJob(FirmwareJobStage.Starting, version));
        var first = await _client.UpdateFirmwareAsync(serial, path, version);
        _logger.LogInformation("Firmware update of Pod {Serial} to {Version} started ({Phase})", serial, version, first.Phase);

        // Service owns the update from here; its answer is the first state, and every later one is pushed.
        _state.ApplyFirmwareUpdate(first);
        Remove(serial);
    }

    /// <summary>The data directory of the Service Nexus is connected to, which is what makes the folder follow the connection.</summary>
    private async Task<string> StagingFolderAsync()
    {
        var environment = await _client.DescribeEnvironmentAsync();
        var folder = FirmwareStaging.Folder(environment.DataDirectory);
        Directory.CreateDirectory(folder);
        return folder;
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

    private void Remove(string serial)
    {
        lock (_gate)
        {
            _jobs.Remove(serial);
        }

        Changed?.Invoke();
    }
}
