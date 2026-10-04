using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Nexus.Firmware;
using Auris.Nexus.Resources;
using Auris.Nexus.Settings;
using Auris.Nexus.State;
using Auris.Nexus.Tests.Firmware;
using Auris.Nexus.Tests.Infrastructure;
using Auris.Nexus.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Nexus.Tests.Updates;

/// <summary>
/// src/Auris.Nexus/CLAUDE.md §11, installing: the installer of the right variant downloaded, checked against the
/// release's checksums and started /QUICK or plain; packs downloaded, checked against the index and handed to the
/// installation's Setup with /PACKAGES; a declined UAC prompt; leftover downloads cleared at startup.
/// </summary>
public sealed class UpdateInstallerTests : IAsyncDisposable
{
    private static readonly string Dev = PodRelease.DevChannel ? "-dev" : "";
    private static readonly byte[] Installer = Encoding.ASCII.GetBytes("pretend this is Auris Setup");
    private static readonly byte[] ItalianPack = Encoding.ASCII.GetBytes("pretend this is a language pack");

    private readonly string _directory = Directory.CreateTempSubdirectory("auris-installer-").FullName;
    private readonly List<IDisposable> _disposables = [];
    private readonly List<IAsyncDisposable> _asyncDisposables = [];
    private readonly List<(string Path, string Arguments, bool Wait)> _launches = [];

    private int _installedItalian = 4;
    private Func<string, string, bool, Task<int?>>? _onLaunch;
    private int _restarts;

    private string UpdatesRoot => Path.Combine(_directory, "updates");

    private static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static FakeGitHub Published(byte[]? sumsFor = null, byte[]? packIndexedAs = null)
    {
        var name = $"Auris-Setup-0.7.0-beta.2{Dev}.exe";
        var github = new FakeGitHub().Release("v0.7.0-beta.2", false,
            (name, Installer),
            ("SHA256SUMS.txt", Encoding.ASCII.GetBytes($"{Sha(sumsFor ?? Installer)}  {name}\n")));
        return github.Release("packages", false,
            ("packages.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                format = 1,
                packages = new[] { new { type = "language", id = "it", name = "Italiano", contract = 4, version = 5, asset = "Auris.Language-it-c4-v5.zip", sha256 = Sha(packIndexedAs ?? ItalianPack) } },
            }))),
            ("Auris.Language-it-c4-v5.zip", ItalianPack));
    }

    private async Task<(UpdateChecker Checker, UpdateInstaller Installer)> StartAsync(FakeGitHub github, string download = LocalSettingsCatalog.UpdateDownload.OnDemand)
    {
        Directory.CreateDirectory(Path.Combine(_directory, "Setup"));
        File.WriteAllBytes(Path.Combine(_directory, "Setup", "Auris-Setup.exe"), []);
        File.WriteAllText(Path.Combine(_directory, "settings.json"), JsonSerializer.Serialize(new Dictionary<string, string>
        {
            [LocalSettingsCatalog.UpdateCheckKey] = LocalSettingsCatalog.UpdateCheck.Never,
            [LocalSettingsCatalog.UpdateDownloadKey] = download,
        }));
        var settings = new LocalSettingsStore(Path.Combine(_directory, "settings.json"), NullLogger<LocalSettingsStore>.Instance);
        await settings.LoadAsync();

        var service = new FakeService().On("status", Fixtures.Ready()).On("list-pods", Array.Empty<PodInfo>()).On("list-audio", Array.Empty<AudioInfo>());
        service.Start();
        var client = Fixtures.Client(service);
        var state = new NexusState(client, NullLogger<NexusState>.Instance);
        var source = github.Source();

        SemanticVersion.TryParse("0.7.0-beta.1", out var current);
        var checker = new UpdateChecker(
            source,
            state,
            settings,
            new UpdateCache(Path.Combine(_directory, "update-cache.json"), NullLogger<UpdateCache>.Instance),
            new UpdateEnvironment(
                current,
                new InstalledAuris(_directory, AppRelease.FullVariant),
                PodRelease.DevChannel,
                () => [new LanguagePack(CultureInfo.GetCultureInfo("it"), "Italiano", 4, _installedItalian, _directory)],
                4),
            TimeProvider.System,
            NullLogger<UpdateChecker>.Instance);
        var installer = new UpdateInstaller(
            checker,
            source,
            settings,
            (path, arguments, wait) =>
            {
                _launches.Add((path, arguments, wait));
                return _onLaunch?.Invoke(path, arguments, wait) ?? Task.FromResult<int?>(0);
            },
            () => _restarts++,
            UpdatesRoot,
            NullLogger<UpdateInstaller>.Instance);

        _asyncDisposables.Add(service);
        _asyncDisposables.Add(client);
        _disposables.AddRange([state, source, checker, installer]);

        await checker.CheckNowAsync();
        return (checker, installer);
    }

    [Fact]
    public async Task AQuickUpdate_DownloadsTheVerifiedInstaller_AndStartsItQuick()
    {
        var (_, installer) = await StartAsync(Published());
        byte[]? started = null;
        _onLaunch = (path, _, _) =>
        {
            started = File.ReadAllBytes(path);
            return Task.FromResult<int?>(null);
        };

        await installer.InstallAppAsync(quick: true);

        var launch = Assert.Single(_launches);
        Assert.Equal($"Auris-Setup-0.7.0-beta.2{Dev}.exe", Path.GetFileName(launch.Path));
        Assert.StartsWith(UpdatesRoot, launch.Path);
        Assert.StartsWith("/QUICK /LOG=", launch.Arguments);
        Assert.False(launch.Wait);
        Assert.Equal(Installer, started);
        Assert.Equal(UpdateJobStage.Installing, installer.Job?.Stage);
    }

    [Fact]
    public async Task ACustomisedUpdate_StartsTheInstallersWizard()
    {
        var (_, installer) = await StartAsync(Published());

        await installer.InstallAppAsync(quick: false);

        Assert.DoesNotContain("/QUICK", Assert.Single(_launches).Arguments);
    }

    [Fact]
    public async Task AnInstallerThatDoesNotMatchItsChecksum_IsNeverStarted_OrKept()
    {
        var (_, installer) = await StartAsync(Published(sumsFor: Encoding.ASCII.GetBytes("something else")));

        await installer.InstallAppAsync(quick: true);

        Assert.Empty(_launches);
        Assert.Equal(UpdateJobStage.Failed, installer.Job?.Stage);
        Assert.Equal("Update_ErrorChecksum", installer.Job?.ErrorKey);
        Assert.Empty(Directory.GetFileSystemEntries(UpdatesRoot));
    }

    [Fact]
    public async Task ADeclinedUacPrompt_LeavesTheDownloadReady_ForTheNextTry()
    {
        var github = Published();
        var (_, installer) = await StartAsync(github);
        _onLaunch = (_, _, _) => throw new Win32Exception(1223);

        await installer.InstallAppAsync(quick: true);
        Assert.Equal(UpdateJobStage.Ready, installer.Job?.Stage);
        var downloads = github.Requests.Count;

        _onLaunch = null;
        await installer.InstallAppAsync(quick: true);
        Assert.Equal(2, _launches.Count);
        Assert.Equal(downloads, github.Requests.Count); // started again from the same download
    }

    [Fact]
    public async Task DownloadRightAway_FetchesTheInstallerAsSoonAsItIsFound()
    {
        var (_, installer) = await StartAsync(Published(), LocalSettingsCatalog.UpdateDownload.Automatic);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (installer.Job?.Stage != UpdateJobStage.Ready && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal(UpdateJobStage.Ready, installer.Job?.Stage);
        Assert.Empty(_launches);
        Assert.Single(Directory.GetDirectories(UpdatesRoot));
    }

    [Fact]
    public async Task APackagesUpdate_HandsTheVerifiedPacksToTheInstallationsSetup_ThenRestartsNexus()
    {
        var (checker, installer) = await StartAsync(Published());
        string[] handed = [];
        _onLaunch = (_, arguments, _) =>
        {
            var folder = arguments.Split('"')[1];
            handed = Directory.GetFiles(folder).Select(Path.GetFileName).Order().ToArray()!;
            _installedItalian = 5; // what Setup would do
            return Task.FromResult<int?>(1);
        };

        await installer.UpdatePackagesAsync();

        var launch = Assert.Single(_launches);
        Assert.Equal(Path.Combine(_directory, "Setup", "Auris-Setup.exe"), launch.Path);
        Assert.StartsWith("/PACKAGES=\"", launch.Arguments);
        Assert.True(launch.Wait);
        Assert.Equal(["Auris.Language-it-c4-v5.zip", "packages.json"], handed);
        Assert.Equal(1, _restarts);
        Assert.Null(installer.Job);
        Assert.Empty(checker.PackageUpdates);
        Assert.Empty(Directory.GetFileSystemEntries(UpdatesRoot));
    }

    [Fact]
    public async Task APackThatDoesNotMatchTheIndex_IsNeverHandedToSetup()
    {
        var (_, installer) = await StartAsync(Published(packIndexedAs: Encoding.ASCII.GetBytes("something else")));

        await installer.UpdatePackagesAsync();

        Assert.Empty(_launches);
        Assert.Equal("Update_ErrorChecksum", installer.Job?.ErrorKey);
        Assert.Equal(0, _restarts);
    }

    [Fact]
    public async Task PacksSetupDidNotInstall_AreReported_AndNexusKeepsRunning()
    {
        var (_, installer) = await StartAsync(Published());

        await installer.UpdatePackagesAsync(); // the fake Setup changes nothing

        Assert.Equal("Update_ErrorPackages", installer.Job?.ErrorKey);
        Assert.Equal(0, _restarts);
    }

    [Fact]
    public async Task LeftoverDownloads_AreClearedAtStartup()
    {
        var leftover = Directory.CreateDirectory(Path.Combine(UpdatesRoot, Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(leftover, "Auris-Setup.exe"), "old");

        await StartAsync(Published());

        Assert.False(Directory.Exists(leftover));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }

        foreach (var disposable in _asyncDisposables)
        {
            await disposable.DisposeAsync();
        }

        Directory.Delete(_directory, recursive: true);
    }
}
