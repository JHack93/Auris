using System.Net;
using System.Net.Http;
using System.Text;

namespace Auris.Nexus.Tests.Firmware;

/// <summary>docs/nexus/11-updates.md §11: the releases are read anonymously, and a refusal is a failure.</summary>
public class GitHubSourceTests
{
    [Fact]
    public async Task TheReleases_AreReadWithoutCredentials()
    {
        var github = new FakeGitHub().Release("pod-v0.6.0-beta.1");
        using var source = github.Source();

        Assert.Single(await source.ListReleasesAsync());
        Assert.Null(github.Requests.Single().Headers.Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ARefusedList_Throws(HttpStatusCode status)
    {
        var github = new FakeGitHub { Refusal = status };
        using var source = github.Source();

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => source.ListReleasesAsync());

        Assert.Equal(status, error.StatusCode);
    }

    [Fact]
    public async Task AnAsset_IsAskedForByItsApiUrl_AsAStreamOfBytes()
    {
        var github = new FakeGitHub().Release("pod-v0.6.0-beta.1", false, ("SHA256SUMS.txt", Encoding.ASCII.GetBytes("sums")));
        using var source = github.Source();
        var asset = (await source.ListReleasesAsync()).Single().Assets.Single();

        using var target = new MemoryStream();
        await source.DownloadAsync(asset, target);

        Assert.Equal("sums", Encoding.ASCII.GetString(target.ToArray()));
        var api = github.Requests.Single(r => r.RequestUri!.AbsolutePath.Contains("/assets/"));
        Assert.Null(api.Headers.Authorization);
        Assert.Contains("application/octet-stream", api.Headers.Accept.ToString());
    }
}
