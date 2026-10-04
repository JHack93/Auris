using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Firmware;

/// <summary>What the device flow hands the user to type at GitHub, and what Nexus then waits on.</summary>
public sealed record DeviceCode(string UserCode, string VerificationUri, string Code, TimeSpan Interval, DateTimeOffset ExpiresAt);

/// <summary>
/// A pasted token or a device-flow sign-in that GitHub did not accept, or a sign-in that ran out of time. <see cref="Key"/>
/// is the resource key the UI shows it with (docs/nexus/09-localization.md §9); the message is for the log.
/// </summary>
public sealed class GitHubSignInException(string key, string message) : Exception(message)
{
    public string Key { get; } = key;
}

/// <summary>
/// Auris's GitHub releases, read the way Auris Setup's light installer reads them (docs/setup/07-light-installer.md §7,
/// docs/nexus/11-updates.md §11), because the repository may be private: through the REST API, trying credentials in
/// order — anonymous, then the <c>gh</c> CLI's own login, then whatever the user signs in with or pastes.
///
/// A token is held in memory only, for this session, and sent only to <c>api.github.com</c> and <c>github.com</c>'s
/// device-flow endpoints. An asset download follows GitHub's redirect to a pre-signed storage URL by hand and without
/// the token, as <c>github-download.ps1</c> does: that host rejects a request carrying both, and a token has no
/// business travelling to a second host anyway.
/// </summary>
public sealed class GitHubSource : IDisposable
{
    public const string Repository = "JHack93/Auris";

    /// <summary>The GitHub App Auris Setup signs in with (Contents: read-only, installed on this repository only). Public by design.</summary>
    public const string ClientId = "Iv23liL7t34JiPPi6y2G";

    private const string ApiBase = "https://api.github.com";

    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<string?>> _cliToken;
    private readonly ILogger<GitHubSource> _logger;
    private readonly Lock _gate = new();
    private string? _token;
    private bool _cliTried;

    public GitHubSource(ILogger<GitHubSource> logger)
        : this(new SocketsHttpHandler { AllowAutoRedirect = false }, GhCliTokenAsync, logger)
    {
    }

    /// <summary>For tests: the HTTP handler and the <c>gh auth token</c> step are the two seams that reach outside.</summary>
    public GitHubSource(HttpMessageHandler handler, Func<CancellationToken, Task<string?>> cliToken, ILogger<GitHubSource> logger)
    {
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Auris-Nexus");
        _cliToken = cliToken;
        _logger = logger;
    }

    /// <summary>True once a token is in hand, from <c>gh</c> or from the user.</summary>
    public bool HasToken
    {
        get
        {
            lock (_gate)
            {
                return _token is not null;
            }
        }
    }

    /// <summary>
    /// Every release of the repository, or null when no credential tried so far can read it — the moment a sign-in is
    /// needed. Anonymous first, so a public repository never asks; then <c>gh auth token</c>, once per session.
    /// </summary>
    public async Task<IReadOnlyList<GitHubRelease>?> ListReleasesAsync(CancellationToken cancellationToken = default)
    {
        var releases = await TryListAsync(Token, cancellationToken);
        if (releases is not null)
        {
            return releases;
        }

        bool tryCli;
        lock (_gate)
        {
            tryCli = !_cliTried && _token is null;
            _cliTried = true;
        }

        if (tryCli && await _cliToken(cancellationToken) is { Length: > 0 } cliToken)
        {
            releases = await TryListAsync(cliToken, cancellationToken);
            if (releases is not null)
            {
                SetToken(cliToken);
                _logger.LogInformation("Reading Auris releases with the gh CLI's login");
                return releases;
            }
        }

        return null;
    }

    /// <summary>A token the user pasted. Kept only if it can read the releases, so a typo is reported, not stored.</summary>
    public async Task UseTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        token = token.Trim();
        if (token.Length == 0 || await TryListAsync(token, cancellationToken) is null)
        {
            throw new GitHubSignInException("GitHub_ErrorToken", "GitHub did not accept this token for the Auris repository.");
        }

        SetToken(token);
    }

    /// <summary>Starts a device-flow sign-in: the code to show, and where the user types it.</summary>
    public async Task<DeviceCode> StartDeviceFlowAsync(CancellationToken cancellationToken = default)
    {
        using var response = await PostFormAsync(
            "https://github.com/login/device/code",
            [new("client_id", ClientId)],
            cancellationToken);
        var json = await ReadJsonAsync(response, cancellationToken);
        if (!json.TryGetProperty("device_code", out var code) || !json.TryGetProperty("user_code", out var userCode))
        {
            throw new GitHubSignInException("GitHub_ErrorFailed", $"GitHub did not start a sign-in (HTTP {(int)response.StatusCode}).");
        }

        var interval = json.TryGetProperty("interval", out var i) ? i.GetInt32() : 5;
        var expires = json.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 900;
        var uri = json.TryGetProperty("verification_uri", out var u) ? u.GetString() : null;
        return new DeviceCode(
            userCode.GetString()!,
            uri ?? "https://github.com/login/device",
            code.GetString()!,
            TimeSpan.FromSeconds(interval),
            DateTimeOffset.UtcNow.AddSeconds(expires));
    }

    /// <summary>
    /// Waits for the user to approve the code at GitHub, then keeps the token. The wait asks GitHub at the interval it
    /// gave — the device flow has no push for "the user approved" — and only while the user is signing in, bounded by
    /// the code's expiry: root CLAUDE.md §4.1's narrow exception for it.
    /// </summary>
    public async Task CompleteDeviceFlowAsync(DeviceCode device, CancellationToken cancellationToken = default)
    {
        var interval = device.Interval;
        while (DateTimeOffset.UtcNow < device.ExpiresAt)
        {
            await Task.Delay(interval, cancellationToken);
            using var response = await PostFormAsync(
                "https://github.com/login/oauth/access_token",
                [
                    new("client_id", ClientId),
                    new("device_code", device.Code),
                    new("grant_type", "urn:ietf:params:oauth:grant-type:device_code"),
                ],
                cancellationToken);
            var json = await ReadJsonAsync(response, cancellationToken);
            if (json.TryGetProperty("access_token", out var token) && token.GetString() is { Length: > 0 } value)
            {
                SetToken(value);
                _logger.LogInformation("Signed in to GitHub for Auris releases");
                return;
            }

            var error = json.TryGetProperty("error", out var e) ? e.GetString() : null;
            switch (error)
            {
                case "authorization_pending":
                    break;
                case "slow_down":
                    interval += TimeSpan.FromSeconds(5);
                    break;
                default:
                    throw error == "access_denied"
                        ? new GitHubSignInException("GitHub_ErrorDeclined", "The sign-in was declined at GitHub.")
                        : new GitHubSignInException("GitHub_ErrorFailed", $"GitHub ended the sign-in ({error ?? $"HTTP {(int)response.StatusCode}"}).");
            }
        }

        throw new GitHubSignInException("GitHub_ErrorExpired", "The sign-in code expired before it was approved.");
    }

    /// <summary>Downloads one asset into <paramref name="target"/>.</summary>
    public async Task DownloadAsync(ReleaseAsset asset, Stream target, CancellationToken cancellationToken = default)
    {
        using var request = ApiRequest(asset.ApiUrl, "application/octet-stream", Token);
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                response.Dispose();

                // Pre-signed: needs no credentials, and must not be sent any.
                response = await _http.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"Download of {asset.Name} failed: HTTP {(int)response.StatusCode}.", null, response.StatusCode);
            }

            await response.Content.CopyToAsync(target, cancellationToken);
        }
        finally
        {
            response.Dispose();
        }
    }

    private string? Token
    {
        get
        {
            lock (_gate)
            {
                return _token;
            }
        }
    }

    private void SetToken(string token)
    {
        lock (_gate)
        {
            _token = token;
        }
    }

    /// <summary>
    /// One page of releases (100, the most GitHub serves at once — far more than Auris publishes). Null when this
    /// credential cannot see the repository: GitHub answers 404 for a private one rather than admit it exists.
    /// </summary>
    private async Task<IReadOnlyList<GitHubRelease>?> TryListAsync(string? token, CancellationToken cancellationToken)
    {
        using var request = ApiRequest($"{ApiBase}/repos/{Repository}/releases?per_page=100", "application/vnd.github+json", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _logger.LogDebug("Releases not readable {How}: HTTP {Status}", token is null ? "anonymously" : "with a token", (int)response.StatusCode);
            return null;
        }

        response.EnsureSuccessStatusCode();
        var json = await ReadJsonAsync(response, cancellationToken);
        var releases = new List<GitHubRelease>();
        foreach (var release in json.EnumerateArray())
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

    private static HttpRequestMessage ApiRequest(string url, string accept, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    private Task<HttpResponseMessage> PostFormAsync(string url, KeyValuePair<string, string>[] form, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Accept.ParseAdd("application/json");
        return _http.SendAsync(request, cancellationToken);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return document.RootElement.Clone();
    }

    /// <summary>
    /// The <c>gh</c> CLI's own login, if it is installed and signed in — nothing to ask the user for. Bounded: a
    /// <c>gh</c> that hangs (a first-run prompt) must not hold the check up.
    /// </summary>
    private static async Task<string?> GhCliTokenAsync(CancellationToken cancellationToken)
    {
        Process? process;
        try
        {
            process = Process.Start(new ProcessStartInfo("gh", "auth token")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null; // gh is not installed
        }

        if (process is null)
        {
            return null;
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                return process.ExitCode == 0 ? output.Trim() : null;
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // It exited on its own in the meantime.
                }

                return null;
            }
        }
    }

    public void Dispose() => _http.Dispose();
}
