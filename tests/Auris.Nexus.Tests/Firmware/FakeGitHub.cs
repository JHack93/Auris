using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Auris.Nexus.Firmware;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Nexus.Tests.Firmware;

/// <summary>
/// GitHub's REST API as far as Nexus uses it: the release list, and assets answered with a redirect to a storage host,
/// as the real API does. <see cref="Token"/> is the one credential it accepts; null makes the repository public.
/// </summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
    private readonly Dictionary<string, byte[]> _storage = new(StringComparer.Ordinal);
    private readonly List<object> _releases = [];
    private readonly List<HttpRequestMessage> _requests = [];

    public string? Token { get; set; }

    /// <summary>No network: every request fails the way an unreachable host does.</summary>
    public bool Offline { get; set; }

    public IReadOnlyList<HttpRequestMessage> Requests => _requests;

    /// <summary>How many times the release list was asked for — one per update check.</summary>
    public int ListRequests => _requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal));

    public FakeGitHub WithToken(string token)
    {
        Token = token;
        return this;
    }

    public FakeGitHub Release(string tag, bool draft = false, params (string Name, byte[] Content)[] assets)
    {
        var listed = new List<object>();
        foreach (var (name, content) in assets)
        {
            var id = $"{tag}/{name}";
            _storage[id] = content;
            listed.Add(new { name, url = $"https://api.github.com/repos/{GitHubSource.Repository}/releases/assets/{Uri.EscapeDataString(id)}" });
        }

        _releases.Add(new { tag_name = tag, draft, html_url = $"https://github.com/{GitHubSource.Repository}/releases/tag/{tag}", assets = listed });
        return this;
    }

    public GitHubSource Source(Func<CancellationToken, Task<string?>>? cliToken = null) =>
        new(this, cliToken ?? (_ => Task.FromResult<string?>(null)), NullLogger<GitHubSource>.Instance);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Offline)
        {
            throw new HttpRequestException("No such host is known.");
        }

        _requests.Add(request);
        var url = request.RequestUri!;

        if (url.Host == "storage.example")
        {
            var stored = _storage[Uri.UnescapeDataString(url.AbsolutePath.TrimStart('/'))];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(stored) });
        }

        var authorized = Token is null || request.Headers.Authorization?.Parameter == Token;
        if (!authorized)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        if (url.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal))
        {
            var json = JsonSerializer.Serialize(_releases);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }

        var asset = Uri.UnescapeDataString(url.AbsolutePath[(url.AbsolutePath.LastIndexOf('/') + 1)..]);
        var redirect = new HttpResponseMessage(HttpStatusCode.Found);
        redirect.Headers.Location = new Uri($"https://storage.example/{Uri.EscapeDataString(asset)}");
        return Task.FromResult(redirect);
    }
}
