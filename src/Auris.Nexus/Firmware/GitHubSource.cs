using System.Net.Http;
using System.Text.Json;

namespace Auris.Nexus.Firmware;

/// <summary>
/// Auris's GitHub releases (docs/nexus/11-updates.md §11), read anonymously through the REST API: the release list, and
/// each asset by its API URL, which GitHub answers with a redirect to its storage host. A refused or failed request
/// throws <see cref="HttpRequestException"/>, an anonymous client's rate limit (HTTP 403) included.
/// </summary>
public sealed class GitHubSource : IDisposable
{
    public const string Repository = "JHack93/Auris";

    private const string ApiBase = "https://api.github.com";

    private readonly HttpClient _http;

    public GitHubSource()
        : this(new SocketsHttpHandler())
    {
    }

    /// <summary>For tests: the HTTP handler is the seam that reaches outside.</summary>
    public GitHubSource(HttpMessageHandler handler)
    {
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Auris-Nexus");
    }

    /// <summary>One page of releases (100, the most GitHub serves at once — far more than Auris publishes).</summary>
    public async Task<IReadOnlyList<GitHubRelease>> ListReleasesAsync(CancellationToken cancellationToken = default)
    {
        using var request = ApiRequest($"{ApiBase}/repos/{Repository}/releases?per_page=100", "application/vnd.github+json");
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GitHub refused the release list: HTTP {(int)response.StatusCode}.", null, response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var releases = new List<GitHubRelease>();
        foreach (var release in document.RootElement.EnumerateArray())
        {
            var assets = release.GetProperty("assets").EnumerateArray()
                .Select(a => new ReleaseAsset(a.GetProperty("name").GetString()!, a.GetProperty("url").GetString()!))
                .ToList();
            releases.Add(new GitHubRelease(
                release.GetProperty("tag_name").GetString()!,
                release.TryGetProperty("draft", out var draft) && draft.GetBoolean(),
                release.GetProperty("html_url").GetString()!,
                assets));
        }

        return releases;
    }

    /// <summary>Downloads one asset into <paramref name="target"/>.</summary>
    public async Task DownloadAsync(ReleaseAsset asset, Stream target, CancellationToken cancellationToken = default)
    {
        using var request = ApiRequest(asset.ApiUrl, "application/octet-stream");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Download of {asset.Name} failed: HTTP {(int)response.StatusCode}.", null, response.StatusCode);
        }

        await response.Content.CopyToAsync(target, cancellationToken);
    }

    private static HttpRequestMessage ApiRequest(string url, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return request;
    }

    public void Dispose() => _http.Dispose();
}
