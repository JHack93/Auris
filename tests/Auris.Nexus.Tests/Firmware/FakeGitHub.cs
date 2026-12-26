using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Auris.Nexus.Firmware;

namespace Auris.Nexus.Tests.Firmware;

/// <summary>
/// GitHub's REST API as far as Nexus uses it: the release list, and assets by their API URL.
/// </summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
    private readonly Dictionary<string, byte[]> _storage = new(StringComparer.Ordinal);
    private readonly List<object> _releases = [];
    private readonly List<HttpRequestMessage> _requests = [];

    /// <summary>When set, every request is answered with this status, as a rate limit (403) is.</summary>
    public HttpStatusCode? Refusal { get; set; }

    /// <summary>No network: every request fails the way an unreachable host does.</summary>
    public bool Offline { get; set; }

    public IReadOnlyList<HttpRequestMessage> Requests => _requests;

    /// <summary>How many times the release list was asked for — one per update check.</summary>
    public int ListRequests => _requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal));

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

    public GitHubSource Source() => new(this);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Offline)
        {
            throw new HttpRequestException("No such host is known.");
        }

        _requests.Add(request);
        var url = request.RequestUri!;

        if (Refusal is { } status)
        {
            return Task.FromResult(new HttpResponseMessage(status));
        }

        if (url.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal))
        {
            var json = JsonSerializer.Serialize(_releases);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }

        var asset = Uri.UnescapeDataString(url.AbsolutePath[(url.AbsolutePath.LastIndexOf('/') + 1)..]);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_storage[asset]) });
    }
}
