<#
    Auris Setup, light installer — downloads release assets from GitHub (docs/setup/07-light-installer.md §7).

      github-download.ps1 -Repo JHack93/Auris -Tag v0.1.0-beta.1 -OutDir <dir> -Assets a.zip,b.zip

    The token, if any, comes from the AURIS_GH_TOKEN environment variable, never from the command line (which
    any process on the machine can read). Verification of what was downloaded is the caller's job: the installer
    checks each file against the SHA-256 compiled into it.

    Assets go through the REST API rather than the browser download URL, which a private repo refuses. The API
    answers an asset request with a redirect to a pre-signed storage URL; that redirect is followed by hand, and
    without the Authorization header — the storage host rejects a request carrying both, and a token has no
    business travelling to a second host anyway.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Repo,
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$OutDir,
    [Parameter(Mandatory)][string[]]$Assets
)

$ErrorActionPreference = 'Stop'

# `powershell -File` does not parse a list argument: -Assets "a.zip","b.zip" arrives as the single string
# "a.zip,b.zip", which is exactly how the installer calls this. Split it here rather than rely on the caller.
$Assets = @($Assets | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.Net.Http

$token = $env:AURIS_GH_TOKEN

$handler = New-Object System.Net.Http.HttpClientHandler
$handler.AllowAutoRedirect = $false
$client = New-Object System.Net.Http.HttpClient($handler)
$client.Timeout = [TimeSpan]::FromMinutes(10)
$client.DefaultRequestHeaders.UserAgent.ParseAdd('Auris-Setup')

function Send-Api([string]$url, [string]$accept) {
    $request = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Get, $url)
    $request.Headers.Accept.ParseAdd($accept)
    $request.Headers.Add('X-GitHub-Api-Version', '2022-11-28')
    if ($token) { $request.Headers.Authorization = New-Object System.Net.Http.Headers.AuthenticationHeaderValue('Bearer', $token) }
    $client.SendAsync($request).GetAwaiter().GetResult()
}

$releaseResponse = Send-Api "https://api.github.com/repos/$Repo/releases/tags/$Tag" 'application/vnd.github+json'
if (-not $releaseResponse.IsSuccessStatusCode) { throw "Release $Tag not readable: HTTP $([int]$releaseResponse.StatusCode)" }
$release = $releaseResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

foreach ($name in $Assets) {
    $asset = $release.assets | Where-Object { $_.name -eq $name } | Select-Object -First 1
    if ($null -eq $asset) { throw "Release $Tag has no asset named $name" }

    $response = Send-Api $asset.url 'application/octet-stream'
    if ([int]$response.StatusCode -ge 300 -and [int]$response.StatusCode -lt 400) {
        $location = $response.Headers.Location
        $response.Dispose()
        # Pre-signed: needs no credentials, and must not be sent any.
        $response = $client.GetAsync($location).GetAwaiter().GetResult()
    }
    if (-not $response.IsSuccessStatusCode) { throw "Download of $name failed: HTTP $([int]$response.StatusCode)" }

    $target = Join-Path $OutDir $name
    $file = [IO.File]::Create($target)
    try { $response.Content.CopyToAsync($file).GetAwaiter().GetResult() } finally { $file.Dispose(); $response.Dispose() }
    Write-Output "Downloaded $name ($((Get-Item $target).Length) bytes)"
}
