<#
    Builds one Auris beta release (docs/setup/03-release-layout.md §3, docs/setup/08-release-pipeline.md §8):

      tools\release\build-release.ps1              build everything into artifacts\release\<version>\
      tools\release\build-release.ps1 -Publish     ...then create the GitHub pre-release with gh
      tools\release\build-release.ps1 -Replace     ...or rebuild an EXISTING release in place: every asset
                                                   replaced, its tag moved to HEAD (force-pushed)
      tools\release\build-release.ps1 -LocalVersion 0.7.0-beta.90
                                                   local test build under another version: no changelog or tag
                                                   checks, never published. Its light installer looks for a
                                                   release of that version, so only the full one is usable

    The version comes from Directory.Build.props and nowhere else. -Publish and -Replace are outward-facing: they
    change GitHub, so they are only run on the user's explicit go-ahead. -Replace exists for a release found
    broken right after publishing, when the user wants the same release fixed rather than a new version.
#>
[CmdletBinding()]
param(
    [switch]$Publish,
    [switch]$Replace,
    # A test build, e.g. two versions to upgrade between: overrides Directory.Build.props' version for this build
    # only (the binaries carry it too), and skips everything a real release must have.
    [string]$LocalVersion,
    # The GitHub App used for the light installer's browser sign-in (docs/setup/07-light-installer.md §7). A Client ID is public by design (device
    # flow uses no secret); pass '' to build a light installer without the browser option.
    [string]$GitHubClientId = 'Iv23liL7t34JiPPi6y2G',
    # Code signing (docs/setup/09-code-signing.md §9): off during beta. Reserved so enabling SignPath later fills in one step.
    [switch]$Sign
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$repo = 'JHack93/Auris'
# Inno Setup 6's compiler: from PATH, else from Inno Setup's own uninstall entry, which records where it went
# (per-user or machine-wide install, either registry view). Never a machine's folder (docs/setup/08-release-pipeline.md §8).
$iscc = Get-Command 'ISCC.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $iscc) {
    $iscc = foreach ($hive in 'HKCU:\SOFTWARE', 'HKLM:\SOFTWARE', 'HKLM:\SOFTWARE\WOW6432Node') {
        $entry = Get-ItemProperty "$hive\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1" -ErrorAction SilentlyContinue
        if ($entry -and $entry.InstallLocation -and (Test-Path (Join-Path $entry.InstallLocation 'ISCC.exe'))) {
            Join-Path $entry.InstallLocation 'ISCC.exe'
        }
    }
    $iscc = $iscc | Select-Object -First 1
}
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found: install it, or put ISCC.exe on PATH (docs/setup/08-release-pipeline.md §8)' }

# --- 1. version -------------------------------------------------------------------------------------------------
$version = ([xml](Get-Content -Raw (Join-Path $repoRoot 'Directory.Build.props'))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($LocalVersion) {
    if ($Publish -or $Replace) { throw '-LocalVersion builds are never published' }
    $version = $LocalVersion
}
if ($version -notmatch '^(\d+)\.(\d+)\.(\d+)-beta\.\d+$') { throw "Version '$version' is not of the form X.Y.Z-beta.N (§2)" }
$numericVersion = "$($Matches[1]).$($Matches[2]).$($Matches[3]).0"
$tag = "v$version"
Write-Host "Auris $version ($tag)$(if ($LocalVersion) { ' - local test build' })" -ForegroundColor Cyan

if ($LocalVersion) {
    $exists = $false
}
else {
# The release notes are this version's CHANGELOG.md section, checked before anything is built so a release can never
# go out without one. The fixed line after it is what every release has to say about installing.
. (Join-Path $PSScriptRoot 'changelog.ps1')
$notes = (Get-ChangelogSection (Join-Path $repoRoot 'CHANGELOG.md') $version $tag -RequireAnchor) + "`n`n---`n" +
    'Beta of Auris Service and Auris Nexus, in two variants: the files marked "-dev" are the Dev-Release, which adds ' +
    'developer tools. Installers are unsigned: expect a SmartScreen warning.'
# Through a file, not an argument: Windows PowerShell 5.1 mangles double quotes inside a native command's arguments
# (root CLAUDE.md §7), and a changelog is full of them. UTF-8 without a BOM, which gh would otherwise publish.
$notesFile = Join-Path ([IO.Path]::GetTempPath()) "auris-notes-$tag.md"
[IO.File]::WriteAllText($notesFile, $notes, [Text.UTF8Encoding]::new($false))

# "release not found" arrives on stderr, which PS 5.1 turns into a terminating error under Stop.
$ErrorActionPreference = 'Continue'
& gh release view $tag --repo $repo *> $null
$exists = $LASTEXITCODE -eq 0
$ErrorActionPreference = 'Stop'
if ($Publish -and $Replace) { throw '-Publish and -Replace are exclusive' }
if ($exists -and -not $Replace) { throw "Release $tag already exists on GitHub; bump Version in Directory.Build.props, or -Replace it" }
if ($Replace -and -not $exists) { throw "Release $tag does not exist; nothing to replace (use -Publish)" }
}

$out = Join-Path $repoRoot "artifacts\release\$version"
$stage = Join-Path $out 'stage'
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force -Path $stage, (Join-Path $stage 'prereqs') | Out-Null

# --- 2. prerequisites for the full installer (docs/setup/06-prerequisites.md §6) ---------------------------------------------------------------
# Fetched fresh each release (the .NET link always points at the latest 10.0 patch) and refused unless
# Authenticode-signed by Microsoft — nothing unverified goes into the installer.
$prereqs = @(
    @{ Name = 'windowsdesktop-runtime-win-x64.exe'; Url = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe' },
    @{ Name = 'MicrosoftEdgeWebview2Setup.exe'; Url = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' }
)
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
foreach ($p in $prereqs) {
    $target = Join-Path $stage "prereqs\$($p.Name)"
    Write-Host "Downloading $($p.Name)..."
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -Uri $p.Url -OutFile $target -UseBasicParsing
    $signature = Get-AuthenticodeSignature $target
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
        throw "$($p.Name) is not validly signed by Microsoft ($($signature.Status), $($signature.SignerCertificate.Subject))"
    }
}

# --- 3. language packs for the full installer (docs/setup/10.1-language-packs.md §10.1) ----------------------------------------------------------
# The same pick the light installer makes at install time: per language, the newest published pack for this Nexus's
# string contract. Only published packs ship: one still only in the repo is reported, not included.
. (Join-Path $PSScriptRoot 'string-contract.ps1')
$contract = Get-StringContract $repoRoot
$packages = Join-Path $stage 'packages'
New-Item -ItemType Directory -Force -Path $packages | Out-Null
$packList = Join-Path $packages 'packs.tsv'
$index = Join-Path $packages 'packages.json'
$ErrorActionPreference = 'Continue'
& gh release download packages --repo $repo --pattern 'packages.json' --dir $packages *> $null
$ErrorActionPreference = 'Stop'
if (Test-Path $index) {
    & (Join-Path $repoRoot 'src\Auris.Setup\language-packs.ps1') -IndexPath $index -Contract $contract -OutFile $packList
    Remove-Item $index
}
else {
    Write-Warning "No 'packages' release: the full installer offers English only"
    [IO.File]::WriteAllText($packList, '', [Text.UTF8Encoding]::new($false))
}
$picked = @([IO.File]::ReadAllLines($packList) | Where-Object { $_ } | ForEach-Object {
    $f = $_ -split "`t"; [pscustomobject]@{ Culture = $f[0]; Version = [int]$f[2]; Asset = $f[3]; Sha = $f[4] } })
foreach ($pack in $picked) {
    & gh release download packages --repo $repo --pattern $pack.Asset --dir $packages
    if ($LASTEXITCODE -ne 0) { throw "Downloading $($pack.Asset) failed" }
    if ((Get-FileHash (Join-Path $packages $pack.Asset) -Algorithm SHA256).Hash.ToLowerInvariant() -ne $pack.Sha) {
        throw "$($pack.Asset) does not match the index"
    }
}
foreach ($dir in Get-ChildItem (Join-Path $repoRoot 'src\Auris.Nexus\Packages\Languages') -Directory) {
    $manifest = [IO.File]::ReadAllText((Join-Path $dir.FullName 'pack.json'), [Text.Encoding]::UTF8) | ConvertFrom-Json
    $shipped = $picked | Where-Object { $_.Culture -eq $dir.Name }
    if ([int]$manifest.contract -eq $contract -and (-not $shipped -or $shipped.Version -lt [int]$manifest.version)) {
        Write-Warning "Language pack $($dir.Name) v$($manifest.version) is not published yet: run tools\release\publish-packages.ps1"
    }
}

# --- 4. installers, once per variant ----------------------------------------------------------------------------
# Both variants go into the one release (docs/setup/03-release-layout.md §3): the normal one with unmarked names, the
# Dev-Release with "-dev" (docs/setup/02-versioning.md §2). Each is published into the same stage folders in turn, so
# the prerequisites and packs above serve both.
$iss = Join-Path $repoRoot 'src\Auris.Setup\Auris-Setup.iss'
$common = @("/DAppVersion=$version", "/DNumericVersion=$numericVersion", "/DStringContract=$contract", "/O$out", '/Q')
foreach ($variant in @(
        @{ Configuration = 'Release'; Suffix = ''; Dev = '0' },
        @{ Configuration = 'Dev-Release'; Suffix = '-dev'; Dev = '1' })) {
    $configuration = $variant.Configuration
    foreach ($component in 'Service', 'Nexus') {
        $target = Join-Path $stage $component
        if (Test-Path $target) { Remove-Item -Recurse -Force $target }
        Write-Host "Publishing Auris.$component ($configuration)..."
        & dotnet publish (Join-Path $repoRoot "src\Auris.$component") -c $configuration -r win-x64 --self-contained false `
            -o $target --nologo -v q -p:Version=$version
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish Auris.$component ($configuration) failed" }
    }

    # Packages ship on their own (docs/setup/10.1-language-packs.md §10.1), not in the Nexus zip.
    $repoPacks = Join-Path $stage 'Nexus\Packages'
    if (Test-Path $repoPacks) { Remove-Item -Recurse -Force $repoPacks }

    $serviceZip = Join-Path $out "Auris.Service-$version$($variant.Suffix).zip"
    $nexusZip = Join-Path $out "Auris.Nexus-$version$($variant.Suffix).zip"
    Compress-Archive -Path (Join-Path $stage 'Service\*') -DestinationPath $serviceZip
    Compress-Archive -Path (Join-Path $stage 'Nexus\*') -DestinationPath $nexusZip
    $serviceSha = (Get-FileHash $serviceZip -Algorithm SHA256).Hash.ToLowerInvariant()
    $nexusSha = (Get-FileHash $nexusZip -Algorithm SHA256).Hash.ToLowerInvariant()

    Write-Host "Compiling full installer ($configuration)..."
    & $iscc @common "/DDev=$($variant.Dev)" '/DLight=0' "/DPayloadDir=$stage" $iss
    if ($LASTEXITCODE -ne 0) { throw "ISCC (full, $configuration) failed" }

    Write-Host "Compiling light installer ($configuration)..."
    & $iscc @common "/DDev=$($variant.Dev)" '/DLight=1' "/DServiceSha256=$serviceSha" "/DNexusSha256=$nexusSha" `
        "/DGitHubClientId=$GitHubClientId" $iss
    if ($LASTEXITCODE -ne 0) { throw "ISCC (light, $configuration) failed" }
}

# --- 5. signing (docs/setup/09-code-signing.md §9) --------------------------------------------------------------------------------------------
if ($Sign) { throw 'Signing is not configured yet (docs/setup/09-code-signing.md §9: SignPath, once the repo is public)' }

# --- 6. checksums -----------------------------------------------------------------------------------------------
$assets = Get-ChildItem $out -File | Where-Object { $_.Extension -in '.zip', '.exe' } | Sort-Object Name
$sums = $assets | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)" }
[IO.File]::WriteAllLines((Join-Path $out 'SHA256SUMS.txt'), [string[]]$sums, [Text.UTF8Encoding]::new($false))

Write-Host ''
Write-Host "Built in $out" -ForegroundColor Green
$assets | ForEach-Object { '  {0,-45} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB) }

# --- 7. publish -------------------------------------------------------------------------------------------------
if (-not ($Publish -or $Replace)) {
    Write-Host ''
    if ($LocalVersion) { Write-Host 'Local test build: not publishable.' }
    else { Write-Host 'Not published. Re-run with -Publish to create the GitHub pre-release (or -Replace to rebuild an existing one).' }
    return
}

if (& git -C $repoRoot status --porcelain) { throw 'Working tree is not clean; commit before publishing' }
$head = (& git -C $repoRoot rev-parse HEAD).Trim()
& git -C $repoRoot fetch origin --quiet
if (-not (& git -C $repoRoot branch -r --contains $head)) { throw "HEAD $head is not pushed to origin; push before publishing" }

$files = @($assets.FullName) + (Join-Path $out 'SHA256SUMS.txt')

if ($Replace) {
    # Same release object and URL; its tag is moved to the commit these assets were built from, so the release
    # never claims code it does not contain. Uploads first: a failure there leaves the old tag in place.
    & gh release upload $tag --repo $repo --clobber @files
    if ($LASTEXITCODE -ne 0) { throw 'gh release upload failed' }
    & git -C $repoRoot tag -f $tag $head
    if ($LASTEXITCODE -ne 0) { throw "git tag -f $tag failed" }
    & git -C $repoRoot push -f origin "refs/tags/$tag"
    if ($LASTEXITCODE -ne 0) { throw "force-push of tag $tag failed" }
    & gh release edit $tag --repo $repo --notes-file $notesFile
    if ($LASTEXITCODE -ne 0) { throw 'gh release edit failed' }
    Write-Host "Replaced every asset of $tag and its notes; tag moved to $head" -ForegroundColor Green
    return
}

& gh release create $tag --repo $repo --target $head --prerelease --title "Auris $version" `
    --notes-file $notesFile @files
if ($LASTEXITCODE -ne 0) { throw 'gh release create failed' }
