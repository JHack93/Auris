using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using Auris.Nexus.Firmware;
using Auris.Nexus.Settings;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Updates;

public enum UpdateJobKind
{
    App,
    Packages,
}

public enum UpdateJobStage
{
    Downloading,

    /// <summary>The app installer is downloaded and verified, waiting for the user to start it.</summary>
    Ready,

    /// <summary>The installer was started: waiting for the UAC prompt and, for packages, for it to finish.</summary>
    Installing,
    Failed,
}

/// <summary>
/// Where an update stands. A failure carries a resource key and the underlying message, as firmware jobs do (docs/nexus/09-localization.md §9).
/// </summary>
public sealed record UpdateJob(UpdateJobKind Kind, UpdateJobStage Stage, string Label, string? ErrorKey = null, string? ErrorDetail = null);

/// <summary>Starts a program the way Explorer would (so Windows asks for elevation), optionally waiting for its exit code.</summary>
public delegate Task<int?> InstallerLauncher(string path, string arguments, bool wait);

/// <summary>
/// Nexus's part of installing an update (docs/nexus/11-updates.md §11). Nexus never installs anything itself: it
/// downloads what Auris Setup needs, checks it, and starts Setup, which asks Windows for elevation (one UAC prompt).
/// <list type="bullet">
/// <item><b>App</b>: the installer of the variant this installation was made with, from the new release, checked against
/// its <c>SHA256SUMS.txt</c>, then run <c>/QUICK</c> (one click: same folder and choices, data kept) or with no switch
/// (its wizard, to change something). Setup closes Nexus, upgrades, restarts Service and starts Nexus again.</item>
/// <item><b>Packages</b>: <c>packages.json</c> and the newer packs, then the installation's own copy of Setup run with
/// <c>/PACKAGES=&lt;folder&gt;</c>, which checks everything again and updates the installed packs. Nexus reads packs at
/// startup, so it restarts once they are in.</item>
/// </list>
/// Downloads go to a fresh folder under <c>updates\</c> in Nexus's local folder; whatever is there when Nexus starts is
/// a finished or abandoned update, and is deleted. With "download right away" set, a newer app is downloaded as soon as
/// it is found, so Update only has to start it.
/// </summary>
public sealed class UpdateInstaller : IDisposable
{
    private readonly UpdateChecker _checker;
    private readonly GitHubSource _github;
    private readonly LocalSettingsStore _settings;
    private readonly InstallerLauncher _launch;
    private readonly Action _restartNexus;
    private readonly string _updatesRoot;
    private readonly ILogger<UpdateInstaller> _logger;
    private readonly Lock _gate = new();

    private UpdateJob? _job;
    private (string Tag, string Path)? _downloadedApp;

    public UpdateInstaller(
        UpdateChecker checker,
        GitHubSource github,
        LocalSettingsStore settings,
        InstallerLauncher launch,
        Action restartNexus,
        string updatesRoot,
        ILogger<UpdateInstaller> logger)
    {
        _checker = checker;
        _github = github;
        _settings = settings;
        _launch = launch;
        _restartNexus = restartNexus;
        _updatesRoot = updatesRoot;
        _logger = logger;

        SweepLeftovers();
        _checker.Changed += OnCheckerChanged;
    }

    public static string DefaultUpdatesRoot { get; } = Path.Combine(Hosting.BuildIdentity.LocalFolder, "updates");

    public event Action? Changed;

    /// <summary>Raised when the user should choose between a quick and a customised update (a notification's Update).</summary>
    public event Action? PromptRequested;

    public UpdateJob? Job
    {
        get
        {
            lock (_gate)
            {
                return _job;
            }
        }
    }

    /// <summary>Asks the UI to show the Quick / Customise choice for the app update on offer.</summary>
    public void RequestPrompt()
    {
        if (_checker.AppUpdate is not null)
        {
            PromptRequested?.Invoke();
        }
    }

    /// <summary>Downloads (unless already done) and verifies the app installer, then starts it.</summary>
    public async Task InstallAppAsync(bool quick)
    {
        var release = _checker.AppUpdate;
        if (release is null || IsBusy())
        {
            return;
        }

        var installer = await DownloadAppAsync(release);
        if (installer is null)
        {
            return;
        }

        Set(new UpdateJob(UpdateJobKind.App, UpdateJobStage.Installing, release.Version.ToString()));
        var arguments = $"{(quick ? "/QUICK " : "")}/LOG=\"{Path.Combine(Path.GetDirectoryName(installer)!, "setup.log")}\"";
        try
        {
            _logger.LogInformation("Starting the {Kind} update to {Tag}: {Installer} {Arguments}", quick ? "quick" : "custom", release.Tag, installer, arguments);
            await _launch(installer, arguments, false);

            // Setup closes Nexus once it runs; until then (the UAC prompt) the job stays Installing.
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            _logger.LogInformation("The update to {Tag} was not allowed to run (UAC declined)", release.Tag);
            Set(new UpdateJob(UpdateJobKind.App, UpdateJobStage.Ready, release.Version.ToString()));
        }
        catch (Win32Exception ex)
        {
            Fail(UpdateJobKind.App, release.Version.ToString(), "Update_ErrorStart", ex.Message);
        }
    }

    /// <summary>Downloads the newer packs and has the installation's Setup install them; Nexus restarts when they are in.</summary>
    public async Task UpdatePackagesAsync()
    {
        var updates = _checker.PackageUpdates;
        var installed = _checker.Installed;
        if (updates.Count == 0 || installed is null || IsBusy())
        {
            return;
        }

        var label = string.Join(", ", updates.Select(u => u.Package.Name ?? u.Package.Id));
        Set(new UpdateJob(UpdateJobKind.Packages, UpdateJobStage.Downloading, label));
        var folder = NewFolder();
        try
        {
            var release = (await _github.ListReleasesAsync())?.FirstOrDefault(r => r.Tag == PackageIndex.ReleaseTag)
                ?? throw new HttpRequestException("The packages release could not be read.");
            await DownloadAsync(release, PackageIndex.AssetName, folder);
            foreach (var update in updates)
            {
                var path = await DownloadAsync(release, update.Package.Asset, folder);
                var hash = await FirmwareStaging.HashAsync(path);
                if (!hash.Equals(update.Package.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new FirmwareChecksumException($"{update.Package.Asset} does not match the packages index.");
                }
            }

            Set(new UpdateJob(UpdateJobKind.Packages, UpdateJobStage.Installing, label));
            var arguments = $"/PACKAGES=\"{folder}\" /LOG=\"{Path.Combine(folder, "setup.log")}\"";
            _logger.LogInformation("Updating packages {Packages}: {Installer} {Arguments}", label, installed.CachedInstaller, arguments);
            await _launch(installed.CachedInstaller, arguments, true);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            _logger.LogInformation("The packages update was not allowed to run (UAC declined)");
            Clear();
            DeleteFolder(folder);
            return;
        }
        catch (FirmwareChecksumException ex)
        {
            Fail(UpdateJobKind.Packages, label, "Update_ErrorChecksum", ex.Message);
            DeleteFolder(folder);
            return;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            Fail(UpdateJobKind.Packages, label, "Update_ErrorDownload", ex.Message);
            DeleteFolder(folder);
            return;
        }

        DeleteFolder(folder);

        // Setup's exit code says nothing useful (a packages-only run always ends as "not installed"); the packs on disk
        // do, and the checker reads them afresh against the index it already has.
        if (_checker.PackageUpdates.Count > 0)
        {
            Fail(UpdateJobKind.Packages, label, "Update_ErrorPackages");
            return;
        }

        _logger.LogInformation("Packages updated: {Packages}", label);
        Clear();
        _restartNexus();
    }

    /// <summary>Forgets a failure, once the user has moved on from it.</summary>
    public void Dismiss()
    {
        lock (_gate)
        {
            if (_job is not { Stage: UpdateJobStage.Failed })
            {
                return;
            }

            _job = null;
        }

        Changed?.Invoke();
    }

    private async Task<string?> DownloadAppAsync(AppRelease release)
    {
        lock (_gate)
        {
            if (_downloadedApp is { } done && done.Tag == release.Tag && File.Exists(done.Path))
            {
                return done.Path;
            }
        }

        Set(new UpdateJob(UpdateJobKind.App, UpdateJobStage.Downloading, release.Version.ToString()));
        var folder = NewFolder();
        try
        {
            var path = Path.Combine(folder, release.Installer.Name);
            using var sums = new MemoryStream();
            await _github.DownloadAsync(release.Sums, sums);
            await using (var file = File.Create(path))
            {
                await _github.DownloadAsync(release.Installer, file);
            }

            await FirmwareStaging.VerifyAsync(path, System.Text.Encoding.UTF8.GetString(sums.ToArray()), release.Installer.Name);
            lock (_gate)
            {
                _downloadedApp = (release.Tag, path);
            }

            _logger.LogInformation("Downloaded and verified {Installer}", release.Installer.Name);
            Set(new UpdateJob(UpdateJobKind.App, UpdateJobStage.Ready, release.Version.ToString()));
            return path;
        }
        catch (FirmwareChecksumException ex)
        {
            Fail(UpdateJobKind.App, release.Version.ToString(), "Update_ErrorChecksum", ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            Fail(UpdateJobKind.App, release.Version.ToString(), "Update_ErrorDownload", ex.Message);
        }

        DeleteFolder(folder);
        return null;
    }

    /// <summary>"Download right away": a newer app found is fetched now, so Update only has to start it.</summary>
    private void OnCheckerChanged()
    {
        Changed?.Invoke();
        if (_checker.AppUpdate is not { } release || IsBusy() || !DownloadsAutomatically())
        {
            return;
        }

        lock (_gate)
        {
            if (_downloadedApp?.Tag == release.Tag)
            {
                return;
            }
        }

        _ = Task.Run(() => DownloadAppAsync(release));
    }

    private bool DownloadsAutomatically()
    {
        try
        {
            return _settings.Get(LocalSettingsCatalog.UpdateDownloadKey) == LocalSettingsCatalog.UpdateDownload.Automatic;
        }
        catch (KeyNotFoundException)
        {
            return false;
        }
    }

    private async Task<string> DownloadAsync(GitHubRelease release, string assetName, string folder)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(assetName, @"^[A-Za-z0-9._-]+$"))
        {
            throw new IOException($"'{assetName}' is not a file name.");
        }

        var asset = release.Assets.FirstOrDefault(a => a.Name.Equals(assetName, StringComparison.OrdinalIgnoreCase))
            ?? throw new HttpRequestException($"{assetName} is not in the {release.Tag} release.");
        var path = Path.Combine(folder, asset.Name);
        await using var file = File.Create(path);
        await _github.DownloadAsync(asset, file);
        return path;
    }

    private bool IsBusy()
    {
        lock (_gate)
        {
            return _job is { Stage: UpdateJobStage.Downloading or UpdateJobStage.Installing };
        }
    }

    private string NewFolder()
    {
        var folder = Path.Combine(_updatesRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Nothing under <c>updates\</c> outlives the run that downloaded it: an update either ran (and Setup restarted Nexus) or was abandoned.</summary>
    private void SweepLeftovers()
    {
        if (!Directory.Exists(_updatesRoot))
        {
            return;
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(_updatesRoot))
        {
            try
            {
                if (Directory.Exists(entry))
                {
                    Directory.Delete(entry, recursive: true);
                }
                else
                {
                    File.Delete(entry);
                }

                _logger.LogInformation("Removed a leftover update download {Path}", entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use (an installer still running from it) or locked: the next start tries again.
                _logger.LogDebug(ex, "Could not remove {Path}", entry);
            }
        }
    }

    private void DeleteFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not remove {Folder}; the next start does", folder);
        }
    }

    private void Fail(UpdateJobKind kind, string label, string key, string? detail = null)
    {
        _logger.LogWarning("{Kind} update failed: {Key} {Detail}", kind, key, detail);
        Set(new UpdateJob(kind, UpdateJobStage.Failed, label, key, detail));
    }

    private void Set(UpdateJob job)
    {
        lock (_gate)
        {
            _job = job;
        }

        Changed?.Invoke();
    }

    private void Clear()
    {
        lock (_gate)
        {
            _job = null;
        }

        Changed?.Invoke();
    }

    /// <summary>The real launcher: through the shell, so the installer's manifest makes Windows ask for elevation.</summary>
    public static async Task<int?> ShellLaunchAsync(string path, string arguments, bool wait)
    {
        using var process = Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = true });
        if (process is null || !wait)
        {
            return null;
        }

        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    public void Dispose() => _checker.Changed -= OnCheckerChanged;
}
