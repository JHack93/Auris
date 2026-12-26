using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Auris.Nexus.Firmware;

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

    /// <summary>GitHub answers an asset's API URL with a redirect to its storage host, which the real handler must follow.</summary>
    [Fact]
    public async Task TheRealHandler_FollowsAnAssetsRedirect()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var root = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serving = AnswerAsync(server, timeout.Token,
            $"HTTP/1.1 302 Found\r\nLocation: {root}/stored\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
            "HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\nsums");

        using var source = new GitHubSource();
        using var target = new MemoryStream();
        await source.DownloadAsync(new ReleaseAsset("SHA256SUMS.txt", $"{root}/asset"), target, timeout.Token);
        await serving;

        Assert.Equal("sums", Encoding.ASCII.GetString(target.ToArray()));
    }

    /// <summary>One connection per response, in order.</summary>
    private static async Task AnswerAsync(TcpListener server, CancellationToken cancellationToken, params string[] responses)
    {
        foreach (var response in responses)
        {
            using var client = await server.AcceptTcpClientAsync(cancellationToken);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(cancellationToken)))
            {
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), cancellationToken);
        }
    }
}
