<#
    Publishes Auris's optional packages (docs/setup/10.1-language-packs.md §10.1, docs/nexus/09-localization.md §9):

      tools\release\publish-packages.ps1            build the packages and the new index into artifacts\packages\
      tools\release\publish-packages.ps1 -Publish   ...then upload them to the `packages` release with gh

    Packages are not versioned with the app. They live in one rolling GitHub release, tag `packages`, beside
    packages.json, the index every installer (and Auris Nexus's package-update check) reads:

      { format: 1, packages: [ { type, id, name, contract, version, asset, sha256 } ] }

    Nothing is ever deleted from it: an older installer still finds the last package written for its contract.
    Types known today, each from its folder under src/Auris.Nexus/Packages/:
      Languages\<culture>\  type `language`, asset Auris.Language-<culture>-c<contract>-v<version>.zip, contract =
                            Nexus's string contract.
      Languages\en\         English: only pack.json is in the repo. Its strings.json is built here from
                            src/Auris.Nexus/Resources/UiText.resx, the one place English is written, so an English
                            fix ships as a pack (bump en\pack.json's version) without an app release.

    A package is published when its (type, id, contract, version) is not in the index yet. One already there with the
    same content is skipped; with different content it is refused — bump `version` in its pack.json. -Publish is
    outward-facing: run only on the user's explicit go-ahead.

    The older `languages` release (languages.json) is frozen: installers up to 0.6.0 read it, nothing writes it.
#>
[CmdletBinding()]
param([switch]$Publish)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$repo = 'JHack93/Auris'
$tag = 'packages'
$packagesRoot = Join-Path $repoRoot 'src\Auris.Nexus\Packages'
$out = Join-Path $repoRoot 'artifacts\packages'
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
if ($exists) { & gh release download $tag --repo $repo --pattern 'packages.json' --dir $out *> $null }
$ErrorActionPreference = 'Stop'
$global:LASTEXITCODE = 0 # "not found" is an answer here, not this script's failure
$indexPath = Join-Path $out 'packages.json'
if ($exists -and -not (Test-Path $indexPath)) { throw "Release '$tag' exists but has no packages.json" }
# The outer @() is what keeps it an array: an `if` expression unrolls a one-element array into the element itself,
# and the += below then fails on an index that holds a single package.
$published = @(if (Test-Path $indexPath) { ([IO.File]::ReadAllText($indexPath, $utf8) | ConvertFrom-Json).packages })

# --- 2. the repo's packages -------------------------------------------------------------------------------------
$new = @()
$resxPath = Join-Path $repoRoot 'src\Auris.Nexus\Resources\UiText.resx'
foreach ($dir in Get-ChildItem (Join-Path $packagesRoot 'Languages') -Directory) {
    $manifest = [IO.File]::ReadAllText((Join-Path $dir.FullName 'pack.json'), $utf8) | ConvertFrom-Json
    $stringsPath = Join-Path $dir.FullName 'strings.json'
    if ($dir.Name -eq 'en') {
        # English is built from the neutral resx, in its order, so it is exactly what a build carries.
        $strings = [ordered]@{}
        foreach ($data in ([xml][IO.File]::ReadAllText($resxPath, $utf8)).root.data) { $strings[$data.name] = $data.value }
        $stringsPath = Join-Path $out 'en-strings.json'
        [IO.File]::WriteAllText($stringsPath, (ConvertTo-Json -InputObject $strings -Depth 2), $utf8)
    }
    $null = [IO.File]::ReadAllText($stringsPath, $utf8) | ConvertFrom-Json
    if ($manifest.language -ne $dir.Name) { throw "$($dir.Name)\pack.json names language '$($manifest.language)'" }
    if ($manifest.type -and $manifest.type -ne 'language') { throw "$($dir.Name)\pack.json is a '$($manifest.type)' package" }
    if ([int]$manifest.contract -ne $contract) {
        throw "$($dir.Name)\pack.json is for string contract $($manifest.contract); this Nexus is $contract"
    }

    $asset = "Auris.Language-$($dir.Name)-c$contract-v$($manifest.version).zip"
    $zip = Join-Path $out $asset
    # Fixed timestamps, so the same content gives the same zip and a re-run is recognised as unchanged.
    $stage = Join-Path $out "stage\$($dir.Name)"
    New-Item -ItemType Directory -Force -Path $stage | Out-Null
    Copy-Item (Join-Path $dir.FullName 'pack.json') $stage
    Copy-Item $stringsPath (Join-Path $stage 'strings.json')
    foreach ($file in 'pack.json', 'strings.json') {
        (Get-Item (Join-Path $stage $file)).LastWriteTimeUtc = [datetime]'2000-01-01'
    }
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
    $sha = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()

    $existing = $published | Where-Object {
        $_.type -eq 'language' -and $_.id -eq $dir.Name -and [int]$_.contract -eq $contract -and [int]$_.version -eq [int]$manifest.version }
    if ($existing) {
        if ($existing.sha256 -eq $sha) { Write-Host "  $asset already published, unchanged"; Remove-Item $zip; continue }
        throw "$asset is already published with different content: bump version in $($dir.Name)\pack.json"
    }

    $entry = [ordered]@{ type = 'language'; id = $dir.Name; name = $manifest.nativeName; contract = $contract;
        version = [int]$manifest.version; asset = $asset; sha256 = $sha }
    $published += [pscustomobject]$entry
    $new += $asset
    Write-Host "  $asset (new)" -ForegroundColor Green
}
Remove-Item -Recurse -Force (Join-Path $out 'stage'), (Join-Path $out 'en-strings.json') -ErrorAction SilentlyContinue

if ($new.Count -eq 0) { Write-Host 'Nothing new to publish.'; return }

$sorted = @($published | Sort-Object type, id, { [int]$_.contract }, { [int]$_.version })
[IO.File]::WriteAllText($indexPath, (ConvertTo-Json -InputObject ([ordered]@{ format = 1; packages = $sorted }) -Depth 4), $utf8)

if (-not $Publish) {
    Write-Host ''
    Write-Host "Built in $out. Re-run with -Publish to upload $($new.Count) package(s) and the index."
    return
}

# --- 3. publish -------------------------------------------------------------------------------------------------
if (& git -C $repoRoot status --porcelain -- $packagesRoot) { throw 'Packages have uncommitted changes; commit before publishing' }
$files = @($new | ForEach-Object { Join-Path $out $_ })
if (-not $exists) {
    # Never "Latest": that label belongs to the app's own releases.
    & gh release create $tag --repo $repo --target main --prerelease --title 'Auris packages' `
        --notes 'Optional packages for Auris (language packs today), installed by Auris Setup. Not tied to an app version.' @files $indexPath
    if ($LASTEXITCODE -ne 0) { throw 'gh release create failed' }
}
else {
    # Packages first: an index is only ever uploaded once everything it names is there.
    & gh release upload $tag --repo $repo @files
    if ($LASTEXITCODE -ne 0) { throw 'gh release upload failed' }
    & gh release upload $tag --repo $repo --clobber $indexPath
    if ($LASTEXITCODE -ne 0) { throw 'gh release upload (index) failed' }
}
Write-Host "Published $($new.Count) package(s) to '$tag'" -ForegroundColor Green
