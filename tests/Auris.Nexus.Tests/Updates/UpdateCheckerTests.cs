using System.Globalization;
using System.Text;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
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
/// docs/nexus/11-updates.md §11: what is offered (app, packages, firmware) and when GitHub is asked — the check
/// interval, the cache that may say "nothing new" but must confirm "something new" online, and quiet offline handling.
/// </summary>
public sealed class UpdateCheckerTests : IAsyncDisposable
{
    private static readonly string Dev = PodRelease.DevChannel ? "-dev" : "";
    private static readonly DateTimeOffset Now = new(2026, 10, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Sums = Encoding.ASCII.GetBytes("00  x\n");

    private readonly string _directory = Directory.CreateTempSubdirectory("auris-updates-").FullName;
    private readonly List<IDisposable> _disposables = [];
    private readonly List<IAsyncDisposable> _asyncDisposables = [];
    private FakeService? _service;

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static FakeGitHub WithApp(FakeGitHub github, string version) =>
        github.Release($"v{version}", false,
            ($"Auris-Setup-{version}{Dev}.exe", [1]),
            ($"Auris-Setup-Light-{version}{Dev}.exe", [2]),
            ("SHA256SUMS.txt", Sums));

    private static FakeGitHub Packages(FakeGitHub github, params (string Id, int Version)[] packs) =>
        github.Release("packages", false, ("packages.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            format = 1,
            packages = packs.Select(p => new { type = "language", id = p.Id, name = p.Id, contract = 4, version = p.Version, asset = $"Auris.Language-{p.Id}-c4-v{p.Version}.zip", sha256 = "00" }),
        }))));

    private void SeedCache(DateTimeOffset lastCheck, params GitHubRelease[] releases) =>
        File.WriteAllText(Path.Combine(_directory, "update-cache.json"), JsonSerializer.Serialize(
            new UpdateCacheData { LastSuccessfulCheck = lastCheck, Releases = releases }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

    private static GitHubRelease CachedApp(string version) =>
        new($"v{version}", false, "https://example/release", [
            new ReleaseAsset($"Auris-Setup-{version}{Dev}.exe", "https://api.github.com/x"),
            new ReleaseAsset("SHA256SUMS.txt", "https://api.github.com/y"),
        ]);

    /// <summary>A checker for an installed full Auris at <paramref name="current"/>, with the check interval set, and its settings loaded (startup).</summary>
    private async Task<UpdateChecker> StartAsync(
        FakeGitHub github,
        string interval = LocalSettingsCatalog.UpdateCheck.Daily,
        string current = "0.7.0-beta.1",
        int installedItalian = 0,
        bool load = true,
        PodInfo[]? pods = null)
    {
        File.WriteAllText(Path.Combine(_directory, "settings.json"), JsonSerializer.Serialize(new Dictionary<string, string>
        {
            [LocalSettingsCatalog.UpdateCheckKey] = interval,
        }));
        var settings = new LocalSettingsStore(Path.Combine(_directory, "settings.json"), NullLogger<LocalSettingsStore>.Instance);

        var service = new FakeService().On("status", Fixtures.Ready()).On("list-pods", pods ?? []).On("list-audio", Array.Empty<AudioInfo>());
        service.Start();
        _service = service;
        var client = Fixtures.Client(service);
        var state = new NexusState(client, NullLogger<NexusState>.Instance);

        // An installation from 0.7.0 on: the installer copy that updates packages is there.
        Directory.CreateDirectory(Path.Combine(_directory, "Setup"));
        File.WriteAllBytes(Path.Combine(_directory, "Setup", "Auris-Setup.exe"), []);

        IReadOnlyList<LanguagePack> packs = installedItalian > 0
            ? [new LanguagePack(CultureInfo.GetCultureInfo("it"), "Italiano", 4, installedItalian, _directory)]
            : [];
        SemanticVersion.TryParse(current, out var version);
        var checker = new UpdateChecker(
            github.Source(),
            state,
            settings,
            new UpdateCache(Path.Combine(_directory, "update-cache.json"), NullLogger<UpdateCache>.Instance),
            new UpdateEnvironment(version, new InstalledAuris(_directory, Auris.Nexus.Updates.AppRelease.FullVariant), PodRelease.DevChannel, () => packs, 4),
            new FixedTime(Now),
            NullLogger<UpdateChecker>.Instance);

        _asyncDisposables.Add(service);
        _asyncDisposables.Add(client);
        _disposables.AddRange([state, checker]);

        if (load)
        {
            await settings.LoadAsync();
        }

        if (pods is not null)
        {
            await client.ConnectAsync();
        }

        return checker;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    // --- versions and releases ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("0.7.0-beta.2", "0.7.0-beta.10")]
    [InlineData("0.7.0-beta.9", "0.7.0")]
    [InlineData("0.6.9", "0.7.0-beta.1")]
    [InlineData("0.7.0-alpha", "0.7.0-beta")]
    [InlineData("0.7.0-beta", "0.7.0-beta.1")]
    [InlineData("0.7.0-beta.1", "0.7.0-beta.dev")]
    public void SemanticVersions_FollowSemVerPrecedence(string lower, string higher)
    {
        Assert.True(SemanticVersion.TryParse(lower, out var a));
        Assert.True(SemanticVersion.TryParse(higher, out var b));
        Assert.True(a < b);
        Assert.True(b > a);
    }

    [Fact]
    public void BuildMetadata_IsIgnored_AndNonsenseIsRefused()
    {
        Assert.True(SemanticVersion.TryParse("0.7.0-beta.1+978a960f", out var version));
        Assert.Equal("0.7.0-beta.1", version.ToString());
        Assert.False(SemanticVersion.TryParse("0.7", out _));
        Assert.False(SemanticVersion.TryParse("0.7.0-", out _));
        Assert.False(SemanticVersion.TryParse("v0.7.0", out _));
    }

    [Fact]
    public void TheLatestAppRelease_IsTheNewestWithThisVariantsInstaller_IgnoringOtherTags()
    {
        GitHubRelease Release(string tag, params string[] assets) =>
            new(tag, false, "", assets.Select(a => new ReleaseAsset(a, a)).ToList());

        var releases = new[]
        {
            Release("v0.7.0-beta.1", $"Auris-Setup-0.7.0-beta.1{Dev}.exe", "SHA256SUMS.txt"),
            Release("v0.7.0-beta.2", $"Auris-Setup-Light-0.7.0-beta.2{Dev}.exe", "SHA256SUMS.txt"), // light only
            Release("v0.7.0-beta.3", $"Auris-Setup-0.7.0-beta.3{Dev}.exe"), // no checksums
            Release("pod-v0.8.0-dev-beta.1", "Auris.Pod-0.8.0-dev-beta.1.uf2", "SHA256SUMS.txt"),
            Release("packages", "packages.json"),
        };

        Assert.Equal("v0.7.0-beta.1", Auris.Nexus.Updates.AppRelease.Latest(releases, Auris.Nexus.Updates.AppRelease.FullVariant, PodRelease.DevChannel)?.Tag);
        Assert.Equal("v0.7.0-beta.2", Auris.Nexus.Updates.AppRelease.Latest(releases, Auris.Nexus.Updates.AppRelease.LightVariant, PodRelease.DevChannel)?.Tag);
    }

    [Fact]
    public void ADevInstallation_IsNotOfferedANewerNormalOnlyRelease()
    {
        // Releases after 1.0.0-beta.1 carry no "-dev" installers (docs/setup/02-versioning.md §2): a Dev-Release Nexus
        // finds nothing newer and never switches the installation to the normal variant.
        GitHubRelease Release(string tag, params string[] assets) =>
            new(tag, false, "", assets.Select(a => new ReleaseAsset(a, a)).ToList());

        var releases = new[]
        {
            Release("v1.0.0-beta.1", "Auris-Setup-1.0.0-beta.1.exe", "Auris-Setup-1.0.0-beta.1-dev.exe", "SHA256SUMS.txt"),
            Release("v1.0.0-beta.2", "Auris-Setup-1.0.0-beta.2.exe", "SHA256SUMS.txt"),
        };

        Assert.Equal("v1.0.0-beta.1", Auris.Nexus.Updates.AppRelease.Latest(releases, Auris.Nexus.Updates.AppRelease.FullVariant, devChannel: true)?.Tag);
        Assert.Equal("v1.0.0-beta.2", Auris.Nexus.Updates.AppRelease.Latest(releases, Auris.Nexus.Updates.AppRelease.FullVariant, devChannel: false)?.Tag);
    }

    [Fact]
    public void AFinalRelease_OutranksItsBetas_AndLosesToANewerBeta()
    {
        // From 1.0.0 releases are final by default and betas optional (docs/setup/02-versioning.md §2).
        GitHubRelease Release(string version) =>
            new($"v{version}", false, "", [new ReleaseAsset($"Auris-Setup-{version}.exe", ""), new ReleaseAsset("SHA256SUMS.txt", "")]);

        Assert.Equal("v1.0.0", Auris.Nexus.Updates.AppRelease.Latest(
            [Release("1.0.0-beta.1"), Release("1.0.0"), Release("1.0.0-beta.2")], Auris.Nexus.Updates.AppRelease.FullVariant, devChannel: false)?.Tag);
        Assert.Equal("v1.1.0-beta.1", Auris.Nexus.Updates.AppRelease.Latest(
            [Release("1.0.0"), Release("1.1.0-beta.1")], Auris.Nexus.Updates.AppRelease.FullVariant, devChannel: false)?.Tag);
    }

    [Fact]
    public void PackageUpdates_AreNewerVersionsOfInstalledLanguages_ForThisContract()
    {
        var index = PackageIndex.Parse(JsonSerializer.Serialize(new
        {
            format = 1,
            packages = new object[]
            {
                new { type = "language", id = "it", name = "Italiano", contract = 4, version = 5, asset = "a", sha256 = "0" },
                new { type = "language", id = "it", name = "Italiano", contract = 5, version = 9, asset = "b", sha256 = "0" },
                new { type = "language", id = "fr", name = "Français", contract = 4, version = 1, asset = "c", sha256 = "0" },
                new { type = "theme", id = "it", name = "x", contract = 4, version = 99, asset = "d", sha256 = "0" },
            },
        }));
        LanguagePack Installed(string culture, int version) => new(CultureInfo.GetCultureInfo(culture), culture, 4, version, "");

        var update = Assert.Single(index.UpdatesFor([Installed("it", 4)], 4));
        Assert.Equal(5, update.Package.Version);
        Assert.Equal(4, update.InstalledVersion);
        Assert.Empty(index.UpdatesFor([Installed("it", 5)], 4));
    }

    [Fact]
    public void English_IsAlwaysInstalled_SoItsFirstPublishedPackIsOffered()
    {
        var index = PackageIndex.Parse(JsonSerializer.Serialize(new
        {
            format = 1,
            packages = new[] { new { type = "language", id = "en", name = "English", contract = 4, version = 1, asset = "e", sha256 = "0" } },
        }));

        var update = Assert.Single(index.UpdatesFor([], 4));
        Assert.Equal("en", update.Package.Id);
        Assert.Equal(0, update.InstalledVersion);
        Assert.Empty(index.UpdatesFor([new LanguagePack(CultureInfo.GetCultureInfo("en"), "English", 4, 1, "")], 4));
    }

    // --- when GitHub is asked -------------------------------------------------------------------------------------------

    [Fact]
    public async Task AtStartup_WithNoCache_ItChecks_AndOffersANewerApp()
    {
        var github = WithApp(new FakeGitHub(), "0.7.0-beta.2");
        var checker = await StartAsync(github);

        await WaitUntilAsync(() => checker.State == UpdateCheckState.Ready);
        Assert.Equal(1, github.ListRequests);
        Assert.Equal("v0.7.0-beta.2", checker.AppUpdate?.Tag);
        Assert.Equal(Now, checker.LastChecked);
    }

    [Fact]
    public async Task ARunningVersionThatIsCurrent_IsOfferedNothing()
    {
        var checker = await StartAsync(WithApp(new FakeGitHub(), "0.7.0-beta.1"));

        await WaitUntilAsync(() => checker.State == UpdateCheckState.Ready);
        Assert.Null(checker.AppUpdate);
    }

    [Fact]
    public async Task WithinTheInterval_ACacheWithNothingNew_IsTrusted_WithoutAsking()
    {
        SeedCache(Now.AddHours(-2), CachedApp("0.7.0-beta.1"));
        var github = WithApp(new FakeGitHub(), "0.7.0-beta.2"); // GitHub has more, but nothing is due
        var checker = await StartAsync(github);

        await Task.Delay(200);
        Assert.Equal(0, github.ListRequests);
        Assert.Null(checker.AppUpdate);
    }

    [Fact]
    public async Task WithinTheInterval_ACacheThatSaysSomethingNew_IsConfirmedOnlineFirst()
    {
        SeedCache(Now.AddHours(-2), CachedApp("0.7.0-beta.2"));
        var github = WithApp(new FakeGitHub(), "0.7.0-beta.3");
        var checker = await StartAsync(github);

        await WaitUntilAsync(() => checker.State == UpdateCheckState.Ready);
        Assert.Equal(1, github.ListRequests);
        Assert.Equal("v0.7.0-beta.3", checker.AppUpdate?.Tag); // what GitHub has now, not what the cache said
    }

    [Fact]
    public async Task OnceTheIntervalHasPassed_ItChecksAgain()
    {
        SeedCache(Now.AddDays(-8), CachedApp("0.7.0-beta.1"));
        var github = WithApp(new FakeGitHub(), "0.7.0-beta.1");
        await StartAsync(github, LocalSettingsCatalog.UpdateCheck.Weekly);

        await WaitUntilAsync(() => github.ListRequests == 1);
    }

    [Fact]
    public async Task Never_DoesNotAskOnItsOwn_ButCheckNowDoes()
    {
        var github = WithApp(new FakeGitHub(), "0.7.0-beta.2");
        var checker = await StartAsync(github, LocalSettingsCatalog.UpdateCheck.Never);

        await Task.Delay(200);
        Assert.Equal(0, github.ListRequests);
        Assert.Null(checker.AppUpdate);

        await checker.CheckNowAsync();
        Assert.Equal("v0.7.0-beta.2", checker.AppUpdate?.Tag);
    }

    [Fact]
    public async Task Offline_FailsQuietly_KeepsTheCachedOffer_AndRetriesWhenTheNetworkReturns()
    {
        SeedCache(Now.AddHours(-2), CachedApp("0.7.0-beta.2"));
        var github = WithApp(new FakeGitHub { Offline = true }, "0.7.0-beta.2");
        var checker = await StartAsync(github);

        await WaitUntilAsync(() => checker.State == UpdateCheckState.Failed);
        Assert.Equal("v0.7.0-beta.2", checker.AppUpdate?.Tag);
        Assert.Equal(Now.AddHours(-2), checker.LastChecked); // a failed check is not a check

        github.Offline = false;
        checker.OnNetworkAvailable();
        await WaitUntilAsync(() => checker.State == UpdateCheckState.Ready);
        Assert.Equal(Now, checker.LastChecked);
    }

    private static readonly string PodTag = $"pod-v0.8.0{Dev}-beta.1";

    private static GitHubRelease CachedPod() =>
        new(PodTag, false, "https://example/pod", [
            new ReleaseAsset($"Auris.Pod-0.8.0{Dev}-beta.1.uf2", "https://api.github.com/p"),
            new ReleaseAsset("SHA256SUMS.txt", "https://api.github.com/s"),
        ]);

    private static FakeGitHub WithPod(FakeGitHub github) =>
        github.Release(PodTag, false, ($"Auris.Pod-0.8.0{Dev}-beta.1.uf2", [1]), ("SHA256SUMS.txt", Sums));

    private static PodInfo PodOn(string firmware, PodStatus status = PodStatus.Paired, bool connected = true) =>
        Fixtures.Pod(status: status) with
        {
            Connected = connected,
            FirmwareVersion = firmware,
            BuildType = PodRelease.DevChannel ? Auris.Contracts.Protocol.PodBuildType.DevRelease : Auris.Contracts.Protocol.PodBuildType.Release,
        };

    /// <summary>
    /// The reported case (docs/nexus/13-open-items.md): the Pod comes back on older firmware, but it reconnects still
    /// carrying the version last seen on it, and only its handshake reports the older one. That report is when it is
    /// compared with the cache, and being behind is checked online at once and offered.
    /// </summary>
    [Fact]
    public async Task APodThatComesBackOnOlderFirmware_IsCheckedOnline_AndOffered_OnceItReportsIt()
    {
        SeedCache(Now.AddHours(-2), CachedApp("0.7.0-beta.1"), CachedPod());
        var github = WithPod(WithApp(new FakeGitHub(), "0.7.0-beta.1"));
        var checker = await StartAsync(github, pods: [PodOn("0.8.0")]);
        await Task.Delay(200);
        Assert.Equal(0, github.ListRequests); // up to date by the cache, within the interval

        await _service!.PublishAsync(PipeEventNames.PodChanged, PodOn("0.8.0", PodStatus.Disconnected, connected: false));
        await _service.PublishAsync(PipeEventNames.PodChanged, PodOn("0.8.0", PodStatus.Handshaking));
        await _service.PublishAsync(PipeEventNames.PodChanged, PodOn("0.7.9"));

        await WaitUntilAsync(() => github.ListRequests == 1 && checker.State == UpdateCheckState.Ready);
        Assert.Equal(PodTag, checker.LatestPodFor(PodOn("0.7.9"))?.Tag);
    }

    [Fact]
    public async Task APodBehindTheCache_IsCheckedOnArrival_EvenAfterThisRunHasChecked()
    {
        var github = WithPod(WithApp(new FakeGitHub(), "0.7.0-beta.1"));
        var checker = await StartAsync(github, LocalSettingsCatalog.UpdateCheck.EveryStartup, pods: []);
        await WaitUntilAsync(() => checker.State == UpdateCheckState.Ready);

        await _service!.PublishAsync(PipeEventNames.PodChanged, PodOn("0.7.9"));

        await WaitUntilAsync(() => github.ListRequests == 2);
    }

    [Fact]
    public async Task ARefusedList_IsAFailedCheck_AndOffersNothing()
    {
        var github = WithApp(new FakeGitHub(), "0.7.0-beta.2");
        github.Refusal = System.Net.HttpStatusCode.Forbidden;
        var checker = await StartAsync(github);

        await WaitUntilAsync(() => checker.State == UpdateCheckState.Failed);
        Assert.Null(checker.AppUpdate);
    }

    [Fact]
    public async Task NewerPacksOfInstalledLanguages_AreOffered()
    {
        var github = Packages(WithApp(new FakeGitHub(), "0.7.0-beta.1"), ("it", 5), ("fr", 1));
        var checker = await StartAsync(github, installedItalian: 4);

        await WaitUntilAsync(() => checker.State == UpdateCheckState.Ready);
        var update = Assert.Single(checker.PackageUpdates);
        Assert.Equal("it", update.Package.Id);
        Assert.Equal(5, update.Package.Version);
    }

    [Fact]
    public async Task TheCache_KeepsOnlyWhatUpdatesAreReadFrom()
    {
        var github = Packages(WithApp(WithApp(new FakeGitHub(), "0.6.0-beta.1"), "0.7.0-beta.2"), ("it", 5));
        github.Release("languages", false, ("languages.json", [1]));
        var checker = await StartAsync(github);
        await WaitUntilAsync(() => checker.State == UpdateCheckState.Ready);

        var cached = new UpdateCache(Path.Combine(_directory, "update-cache.json"), NullLogger<UpdateCache>.Instance).Load();
        Assert.Equal(["packages", "v0.7.0-beta.2"], cached.Releases.Select(r => r.Tag).Order());
        Assert.Equal(5, Assert.Single(cached.Packages!.Packages).Version);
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
