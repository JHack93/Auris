<#
    Publishes Auris Nexus's language packs (src/Auris.Setup/CLAUDE.md §10, src/Auris.Nexus/CLAUDE.md §9):

      tools\release\publish-languages.ps1            build the packs and the new index into artifacts\languages\
      tools\release\publish-languages.ps1 -Publish   ...then upload them to the `languages` release with gh

    Packs are not versioned with the app. Each lives in one rolling GitHub release, tag `languages`, as
    Auris.Language-<culture>-c<contract>-v<version>.zip, beside languages.json, the index every installer reads.
    Nothing is ever deleted from it: an older installer still finds the last pack written for its string contract.

    A pack in src/Auris.Nexus/Languages/ is published when its (culture, contract, version) is not in the index yet.
    One that is already there with the same content is skipped; with different content it is refused — bump
    `version` in its pack.json. -Publish is outward-facing: run only on the user's explicit go-ahead.
#>
[CmdletBinding()]
param([switch]$Publish)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$repo = 'JHack93/Auris'
$tag = 'languages'
$packsRoot = Join-Path $repoRoot 'src\Auris.Nexus\Languages'
$out = Join-Path $repoRoot 'artifacts\languages'
$utf8 = [Text.UTF8Encoding]::new($false)

. (Join-Path $PSScriptRoot 'string-contract.ps1')
$contract = Get-StringContract $repoRoot
Write-Host "String contract $contract" -ForegroundColor Cyan

if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force -Path $out | Out-Null

# --- 1. the published index, if any -----------------------------------------------------------------------------
$ErrorActionPreference = 'Continue'
& gh release view $tag --repo $repo *> $null
$exists = $LASTEXITCODE -eq 0
if ($exists) { & gh release download $tag --repo $repo --pattern 'languages.json' --dir $out *> $null }
$ErrorActionPreference = 'Stop'
$global:LASTEXITCODE = 0 # "not found" is an answer here, not this script's failure
$indexPath = Join-Path $out 'languages.json'
if ($exists -and -not (Test-Path $indexPath)) { throw "Release '$tag' exists but has no languages.json" }
# The outer @() is what keeps it an array: an `if` expression unrolls a one-element array into the element itself,
# and the += below then fails on an index that holds a single pack.
$packs = @(if (Test-Path $indexPath) { ([IO.File]::ReadAllText($indexPath, $utf8) | ConvertFrom-Json).packs })

# --- 2. the repo's packs ----------------------------------------------------------------------------------------
$new = @()
foreach ($dir in Get-ChildItem $packsRoot -Directory) {
    $manifest = [IO.File]::ReadAllText((Join-Path $dir.FullName 'pack.json'), $utf8) | ConvertFrom-Json
    $null = [IO.File]::ReadAllText((Join-Path $dir.FullName 'strings.json'), $utf8) | ConvertFrom-Json
    if ($manifest.language -ne $dir.Name) { throw "$($dir.Name)\pack.json names language '$($manifest.language)'" }
    if ([int]$manifest.contract -ne $contract) {
        throw "$($dir.Name)\pack.json is for string contract $($manifest.contract); this Nexus is $contract"
    }

    $asset = "Auris.Language-$($dir.Name)-c$contract-v$($manifest.version).zip"
    $zip = Join-Path $out $asset
    # Fixed timestamps, so the same content gives the same zip and a re-run is recognised as unchanged.
    $stage = Join-Path $out "stage\$($dir.Name)"
    New-Item -ItemType Directory -Force -Path $stage | Out-Null
    foreach ($file in 'pack.json', 'strings.json') {
        Copy-Item (Join-Path $dir.FullName $file) $stage
        (Get-Item (Join-Path $stage $file)).LastWriteTimeUtc = [datetime]'2000-01-01'
    }
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
    $sha = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()

    $published = $packs | Where-Object { $_.culture -eq $dir.Name -and [int]$_.contract -eq $contract -and [int]$_.version -eq [int]$manifest.version }
    if ($published) {
        if ($published.sha256 -eq $sha) { Write-Host "  $asset already published, unchanged"; Remove-Item $zip; continue }
        throw "$asset is already published with different content: bump version in $($dir.Name)\pack.json"
    }

    $entry = [ordered]@{ culture = $dir.Name; nativeName = $manifest.nativeName; contract = $contract;
        version = [int]$manifest.version; asset = $asset; sha256 = $sha }
    $packs += [pscustomobject]$entry
    $new += $asset
    Write-Host "  $asset (new)" -ForegroundColor Green
}
Remove-Item -Recurse -Force (Join-Path $out 'stage') -ErrorAction SilentlyContinue

if ($new.Count -eq 0) { Write-Host 'Nothing new to publish.'; return }

$sorted = @($packs | Sort-Object culture, { [int]$_.contract }, { [int]$_.version })
[IO.File]::WriteAllText($indexPath, (ConvertTo-Json -InputObject ([ordered]@{ format = 1; packs = $sorted }) -Depth 4), $utf8)

if (-not $Publish) {
    Write-Host ''
    Write-Host "Built in $out. Re-run with -Publish to upload $($new.Count) pack(s) and the index."
    return
}

# --- 3. publish -------------------------------------------------------------------------------------------------
if (& git -C $repoRoot status --porcelain -- $packsRoot) { throw 'Language packs have uncommitted changes; commit before publishing' }
$files = @($new | ForEach-Object { Join-Path $out $_ })
if (-not $exists) {
    # Never "Latest": that label belongs to the app's own releases.
    & gh release create $tag --repo $repo --target main --prerelease --title 'Auris language packs' `
        --notes 'Language packs for Auris Nexus, installed by Auris Setup. Not tied to an app version.' @files $indexPath
    if ($LASTEXITCODE -ne 0) { throw 'gh release create failed' }
}
else {
    # Packs first: an index is only ever uploaded once everything it names is there.
    & gh release upload $tag --repo $repo @files
    if ($LASTEXITCODE -ne 0) { throw 'gh release upload failed' }
    & gh release upload $tag --repo $repo --clobber $indexPath
    if ($LASTEXITCODE -ne 0) { throw 'gh release upload (index) failed' }
}
Write-Host "Published $($new.Count) pack(s) to '$tag'" -ForegroundColor Green
