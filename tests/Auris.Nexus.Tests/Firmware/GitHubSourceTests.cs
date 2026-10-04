using System.Text;

namespace Auris.Nexus.Tests.Firmware;

/// <summary>
/// docs/nexus/11-updates.md §11, docs/setup/07-light-installer.md §7: credentials in order — anonymous, then gh's own login,
/// then the user — and a token that never travels to the storage host an asset redirects to.
/// </summary>
public class GitHubSourceTests
{
    [Fact]
    public async Task APublicRepository_IsReadAnonymously_AndGhIsNeverAsked()
    {
        var github = new FakeGitHub().Release("pod-v0.6.0-beta.1");
        var asked = false;
        using var source = github.Source(_ => { asked = true; return Task.FromResult<string?>("gh-token"); });

        Assert.Single((await source.ListReleasesAsync())!);
        Assert.False(asked);
        Assert.False(source.HasToken);
        Assert.Null(github.Requests.Single().Headers.Authorization);
    }

    [Fact]
    public async Task APrivateRepository_UsesGhsLogin_WhenItCanReadIt()
    {
        var github = new FakeGitHub { Token = "gh-token" }.Release("pod-v0.6.0-beta.1");
        using var source = github.Source(_ => Task.FromResult<string?>("gh-token"));

        Assert.Single((await source.ListReleasesAsync())!);
        Assert.True(source.HasToken);
    }

    [Fact]
    public async Task WithNoWorkingCredential_ASignInIsNeeded_AndGhIsAskedOnlyOnce()
    {
        var github = new FakeGitHub { Token = "real" };
        var asked = 0;
        using var source = github.Source(_ => { asked++; return Task.FromResult<string?>("wrong"); });

        Assert.Null(await source.ListReleasesAsync());
        Assert.Null(await source.ListReleasesAsync());
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task APastedToken_IsKeptOnlyIfItWorks()
    {
        var github = new FakeGitHub { Token = "real" }.Release("pod-v0.6.0-beta.1");
        using var source = github.Source();

        await Assert.ThrowsAsync<Auris.Nexus.Firmware.GitHubSignInException>(() => source.UseTokenAsync("typo"));
        Assert.False(source.HasToken);

        await source.UseTokenAsync("  real  ");
        Assert.True(source.HasToken);
        Assert.Single((await source.ListReleasesAsync())!);
    }

    [Fact]
    public async Task AnAsset_FollowsTheRedirect_WithoutTheToken()
    {
        var github = new FakeGitHub { Token = "real" }.Release("pod-v0.6.0-beta.1", false, ("SHA256SUMS.txt", Encoding.ASCII.GetBytes("sums")));
        using var source = github.Source();
        await source.UseTokenAsync("real");
        var asset = (await source.ListReleasesAsync())!.Single().Assets.Single();

        using var target = new MemoryStream();
        await source.DownloadAsync(asset, target);

        Assert.Equal("sums", Encoding.ASCII.GetString(target.ToArray()));
        var storage = github.Requests.Single(r => r.RequestUri!.Host == "storage.example");
        Assert.Null(storage.Headers.Authorization);
        var api = github.Requests.Single(r => r.RequestUri!.AbsolutePath.Contains("/assets/"));
        Assert.Equal("real", api.Headers.Authorization?.Parameter);
        Assert.Contains("application/octet-stream", api.Headers.Accept.ToString());
    }
}
