using Auris.Nexus.Firmware;

namespace Auris.Nexus.Tests.Firmware;

/// <summary>docs/nexus/11-updates.md §11: which release is offered, and what "newer" means.</summary>
public class PodReleaseTests
{
    private static GitHubRelease Release(string tag, bool draft = false, bool withImage = true, bool withSums = true)
    {
        var label = tag["pod-v".Length..];
        var assets = new List<ReleaseAsset>();
        if (withImage)
        {
            assets.Add(new ReleaseAsset($"Auris.Pod-{label}.uf2", $"https://api/{tag}/uf2"));
        }

        if (withSums)
        {
            assets.Add(new ReleaseAsset("SHA256SUMS.txt", $"https://api/{tag}/sums"));
        }

        return new GitHubRelease(tag, draft, $"https://github/{tag}", assets);
    }

    [Theory]
    [InlineData("0.6.0", 0, 6, 0)]
    [InlineData("10.20.30", 10, 20, 30)]
    public void Versions_Parse(string text, int major, int minor, int patch)
    {
        Assert.True(FirmwareVersion.TryParse(text, out var version));
        Assert.Equal(new FirmwareVersion(major, minor, patch), version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0.6")]
    [InlineData("0.6.0-beta.1")]
    [InlineData("v0.6.0")]
    public void NotAVersion_DoesNotParse(string? text) => Assert.False(FirmwareVersion.TryParse(text, out _));

    [Fact]
    public void Versions_CompareNumerically_NotAsText()
    {
        Assert.True(new FirmwareVersion(0, 10, 0) > new FirmwareVersion(0, 9, 9));
        Assert.True(new FirmwareVersion(1, 0, 0) > new FirmwareVersion(0, 99, 99));
    }

    [Fact]
    public void TheLatest_IsTheHighestVersion_ThenTheHighestBetaOfIt()
    {
        var latest = PodRelease.Latest(
            [Release("pod-v0.6.0-beta.3"), Release("pod-v0.10.0-beta.1"), Release("pod-v0.10.0-beta.2"), Release("pod-v0.9.0-beta.9")],
            devChannel: false);

        Assert.Equal("pod-v0.10.0-beta.2", latest?.Tag);
        Assert.Equal(new FirmwareVersion(0, 10, 0), latest?.Version);
        Assert.Equal("Auris.Pod-0.10.0-beta.2.uf2", latest?.Image.Name);
    }

    [Fact]
    public void EachChannel_OffersOnlyItsOwnBuilds()
    {
        GitHubRelease[] releases = [Release("pod-v0.7.0-dev-beta.1"), Release("pod-v0.6.0-beta.1")];

        Assert.Equal("pod-v0.7.0-dev-beta.1", PodRelease.Latest(releases, devChannel: true)?.Tag);
        Assert.Equal("pod-v0.6.0-beta.1", PodRelease.Latest(releases, devChannel: false)?.Tag);
    }

    [Fact]
    public void OneTag_CarriesBothVariants_ToldApartByTheImage()
    {
        var release = new GitHubRelease("pod-v0.7.0-beta.1", false, "https://github/pod-v0.7.0-beta.1",
        [
            new ReleaseAsset("Auris.Pod-0.7.0-beta.1.uf2", "https://api/normal"),
            new ReleaseAsset("Auris.Pod-0.7.0-dev-beta.1.uf2", "https://api/dev"),
            new ReleaseAsset("SHA256SUMS.txt", "https://api/sums"),
        ]);

        Assert.Equal("Auris.Pod-0.7.0-dev-beta.1.uf2", PodRelease.Latest([release], devChannel: true)?.Image.Name);
        Assert.Equal("Auris.Pod-0.7.0-beta.1.uf2", PodRelease.Latest([release], devChannel: false)?.Image.Name);
    }

    [Fact]
    public void AnOlderDevTag_IsStillTheDevChannels_AndNewerOneTagReleasesWin()
    {
        var older = Release("pod-v0.6.0-dev-beta.1");
        var newer = new GitHubRelease("pod-v0.7.0-beta.1", false, "",
            [new ReleaseAsset("Auris.Pod-0.7.0-dev-beta.1.uf2", ""), new ReleaseAsset("SHA256SUMS.txt", "")]);

        Assert.Equal(["pod-v0.7.0-beta.1", "pod-v0.6.0-dev-beta.1"], PodRelease.Creatable([older, newer], devChannel: true).Select(r => r.Tag));
        Assert.Empty(PodRelease.Creatable([older, newer], devChannel: false));
    }

    [Fact]
    public void ANewerNormalOnlyRelease_IsNotTheDevChannels()
    {
        // From after 1.0.0-beta.1 releases carry the normal image only (docs/nexus/11-updates.md §11): the Dev channel
        // keeps the last developer build and never falls back to the normal one.
        var older = new GitHubRelease("pod-v1.0.0-beta.1", false, "",
            [new ReleaseAsset("Auris.Pod-1.0.0-dev-beta.1.uf2", ""), new ReleaseAsset("SHA256SUMS.txt", "")]);
        var newer = Release("pod-v1.0.1-beta.1");

        Assert.Equal("pod-v1.0.0-beta.1", PodRelease.Latest([older, newer], devChannel: true)?.Tag);
        Assert.Equal("pod-v1.0.1-beta.1", PodRelease.Latest([older, newer], devChannel: false)?.Tag);
    }

    [Fact]
    public void Drafts_AppReleases_AndReleasesMissingAFile_AreNotCandidates()
    {
        var latest = PodRelease.Latest(
            [
                Release("pod-v0.9.0-beta.1", draft: true),
                Release("pod-v0.8.0-beta.1", withSums: false),
                Release("pod-v0.7.0-beta.1", withImage: false),
                new GitHubRelease("v0.9.0-beta.1", false, "", [new ReleaseAsset("SHA256SUMS.txt", "")]),
                new GitHubRelease("languages", false, "", []),
                Release("pod-v0.5.0-beta.1"),
            ],
            devChannel: false);

        Assert.Equal("pod-v0.5.0-beta.1", latest?.Tag);
    }

    [Fact]
    public void AFinalRelease_IsRead_AndOutranksEveryBetaOfItsVersion()
    {
        GitHubRelease[] releases = [Release("pod-v1.1.0-beta.1"), Release("pod-v1.1.0"), Release("pod-v1.1.0-beta.7"), Release("pod-v1.0.0")];

        var latest = PodRelease.Latest(releases, devChannel: false);

        Assert.Equal("pod-v1.1.0", latest?.Tag);
        Assert.Null(latest?.Beta);
        Assert.Equal("Auris.Pod-1.1.0.uf2", latest?.Image.Name);
        Assert.Equal(["pod-v1.1.0", "pod-v1.0.0"], PodRelease.Creatable(releases, devChannel: false).Select(r => r.Tag));
    }

    [Fact]
    public void ABetaOfANewerVersion_OutranksTheOlderFinal() =>
        Assert.Equal("pod-v1.2.0-beta.1", PodRelease.Latest([Release("pod-v1.1.0"), Release("pod-v1.2.0-beta.1")], devChannel: false)?.Tag);

    [Fact]
    public void AFinalRelease_FindsItsDevImageByName()
    {
        var release = new GitHubRelease("pod-v1.2.0", false, "",
            [new ReleaseAsset("Auris.Pod-1.2.0-dev.uf2", ""), new ReleaseAsset("SHA256SUMS.txt", "")]);

        Assert.Equal("Auris.Pod-1.2.0-dev.uf2", PodRelease.Latest([release], devChannel: true)?.Image.Name);
    }

    [Theory]
    [InlineData("pod-v1.1.0-beta")]
    [InlineData("pod-v1.1.0-rc.1")]
    [InlineData("pod-v1.1.0-dev")]
    [InlineData("pod-v1.1")]
    public void MalformedTags_AreNotReleases(string tag) =>
        Assert.Null(PodRelease.TryRead(new GitHubRelease(tag, false, "", [new ReleaseAsset("SHA256SUMS.txt", "")]), devChannel: false));

    [Fact]
    public void NoReleaseOfTheChannel_IsNone() =>
        Assert.Null(PodRelease.Latest([Release("pod-v0.5.0-dev-beta.1")], devChannel: false));

    [Fact]
    public void Creatable_IsEveryVersionFromTheFirstWithSlots_NewestFirst_EachAtItsHighestBeta()
    {
        var releases = new[]
        {
            Release("pod-v0.5.0-dev-beta.1"),    // before the A/B layout
            Release("pod-v0.6.0-dev-beta.1"),
            Release("pod-v0.6.0-dev-beta.3"),
            Release("pod-v0.6.0-dev-beta.2"),
            Release("pod-v0.7.0-dev-beta.1"),
            Release("pod-v0.8.0-dev-beta.1", draft: true),
            Release("pod-v0.9.0-dev-beta.1", withSums: false),
            Release("pod-v0.7.1-beta.1"),        // the other channel
        };

        var creatable = PodRelease.Creatable(releases, devChannel: true);

        Assert.Equal(["pod-v0.7.0-dev-beta.1", "pod-v0.6.0-dev-beta.3"], creatable.Select(r => r.Tag));
        Assert.Equal("pod-v0.7.1-beta.1", Assert.Single(PodRelease.Creatable(releases, devChannel: false)).Tag);
    }
}
