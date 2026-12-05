<#
    Builds one Auris release (docs/setup/03-release-layout.md §3, docs/setup/08-release-pipeline.md §8): a final release
    when Directory.Build.props' version is X.Y.Z, the optional beta (a GitHub pre-release) when it is X.Y.Z-beta.N.

      tools\release\build-release.ps1              build everything into artifacts\release\<version>\
      tools\release\build-release.ps1 -Publish     ...then create the GitHub release with gh
      tools\release\build-release.ps1 -Publish -Draft
                                                   ...as a draft the user publishes on GitHub (how CI publishes)
      tools\release\build-release.ps1 -Replace     ...or rebuild an EXISTING release in place: every asset
                                                   replaced, its tag moved to HEAD (force-pushed)
      tools\release\build-release.ps1 -LocalVersion 0.7.0-beta.90
                                                   local test build under another version: no changelog or tag
                                                   checks, never published. Its light installer looks for a
                                                   release of that version, so only the full one is usable
      tools\release\build-release.ps1 -Stage Build   run only some stages (Build, Package, Release), e.g. one CI
                                                   step each: Package uses what Build left in
                                                   artifacts\release\<version>\build\, Release what Package left

    Stages: Build publishes Service and Nexus (normal variant; a -LocalVersion build adds the Dev-Release); Package fetches the prerequisites and language packs,
    zips, compiles the installers and writes the checksums; Release creates or replaces the GitHub release and runs
    only with -Publish or -Replace. Without -Stage, Build and Package run, and Release too with -Publish or -Replace.

    The version comes from Directory.Build.props and nowhere else. -Publish and -Replace are outward-facing: they
    change GitHub, so they are only run on the user's explicit go-ahead. -Replace exists for a release found
    broken right after publishing, when the user wants the same release fixed rather than a new version.
#>
[CmdletBinding()]
param(
    [ValidateSet('Build', 'Package', 'Release')]
    [string[]]$Stage,
    [switch]$Publish,
    [switch]$Replace,
    # With -Publish: a draft release, no tag until the user publishes it on GitHub. CI's way to keep the publish
    # go-ahead with the user (docs/setup/08-release-pipeline.md §8).
    [switch]$Draft,
    # A test build, e.g. two versions to upgrade between: overrides Directory.Build.props' version for this build
    # only (the binaries carry it too), and skips everything a real release must have.
    [string]$LocalVersion,
    # The GitHub App used for the light installer's browser sign-in (docs/setup/07-light-installer.md §7). A Client ID is public by design (device
    # flow uses no secret); pass '' to build a light installer without the browser option.
    [string]$GitHubClientId = 'Iv23liL7t34JiPPi6y2G',
    # Code signing (docs/setup/09-code-signing.md §9): off until SignPath is set up. Reserved so enabling SignPath later fills in one step.
    [switch]$Sign
)

$ErrorActionPreference = 'Stop'
if (-not $Stage) { $Stage = @('Build', 'Package') + @(if ($Publish -or $Replace) { 'Release' }) }
if (($Stage -contains 'Release') -ne [bool]($Publish -or $Replace)) { throw 'The Release stage runs with -Publish or -Replace, and only with it' }
# Code signing (docs/setup/09-code-signing.md §9) will sign Build's binaries and Package's installers.
if ($Draft -and -not $Publish) { throw '-Draft goes with -Publish' }
if ($Sign) { throw 'Signing is not configured yet (docs/setup/09-code-signing.md §9: SignPath, once the repo is public)' }
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$repo = 'JHack93/Auris'
# --- 1. version -------------------------------------------------------------------------------------------------
$version = ([xml](Get-Content -Raw (Join-Path $repoRoot 'Directory.Build.props'))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($LocalVersion) {
    if ($Publish -or $Replace) { throw '-LocalVersion builds are never published' }
    $version = $LocalVersion
}
if ($version -notmatch '^(\d+)\.(\d+)\.(\d+)(-beta\.\d+)?$') { throw "Version '$version' is not of the form X.Y.Z or X.Y.Z-beta.N (§2)" }
$numericVersion = "$($Matches[1]).$($Matches[2]).$($Matches[3]).0"
# A final release by default; a -beta.N version is the optional beta, for a build that carries untested or
# unfinished work, published as a GitHub pre-release so it never becomes Latest (docs/setup/02-versioning.md §2).
$isBeta = [bool]$Matches[4]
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
    "$(if ($isBeta) { 'Beta of Auris Service and Auris Nexus' } else { 'Auris Service and Auris Nexus' }). " +
    'Installers are unsigned: expect a SmartScreen warning.'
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
# Build's output (one folder per configuration, kept for Package), the installers' payload, and the assets beside them.
$build = Join-Path $out 'build'
$payload = Join-Path $out 'stage'
# A release carries the normal variant only, from 1.0 (docs/setup/03-release-layout.md §3); a local test build also
# builds the Dev-Release, marked "-dev" (docs/setup/02-versioning.md §2), since that is how it is now obtained.
$variants = @(@{ Configuration = 'Release'; Suffix = ''; Dev = '0' }) +
    @(if ($LocalVersion) { @{ Configuration = 'Dev-Release'; Suffix = '-dev'; Dev = '1' } })

# --- 2. build: Service and Nexus, once per variant ---------------------------------------------------------------
if ($Stage -contains 'Build') {
    # global.json names the release SDK and lets newer ones build too; CI installs exactly the named one, so a newer
    # local SDK builds binaries that differ from CI's (docs/setup/08-release-pipeline.md §8.1).
    $releaseSdk = ([IO.File]::ReadAllText((Join-Path $repoRoot 'global.json')) | ConvertFrom-Json).sdk.version
    $sdk = (& dotnet --version).Trim()
    if ($sdk -ne $releaseSdk) {
        Write-Warning "Building with SDK $sdk, not the release SDK $releaseSdk in global.json: update global.json to $sdk, or the binaries will differ from CI's"
    }
    # A fresh checkout writes every text file with CRLF (.gitattributes); a tool that rewrites one with LF leaves it
    # unchanged to git but different to the compiler, so the binaries differ from CI's (§8.1).
    $drifted = @(& git -C $repoRoot ls-files --eol | Where-Object { $_ -match '^\S+\s+w/(lf|mixed)\s' })
    if ($drifted) {
        Write-Warning "$($drifted.Count) files have LF line endings in the working copy, unlike a fresh checkout: the binaries will differ from CI's. Re-check them out (§8.1)"
    }
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    foreach ($variant in $variants) {
        $configuration = $variant.Configuration
        foreach ($component in 'Service', 'Nexus') {
            Write-Host "Publishing Auris.$component ($configuration)..."
            # ContinuousIntegrationBuild maps source paths to /_/: no machine path in the binaries (root CLAUDE.md §7),
            # and CI and local builds of one commit come out the same (docs/setup/08-release-pipeline.md §8.1).
            & dotnet publish (Join-Path $repoRoot "src\Auris.$component") -c $configuration -r win-x64 --self-contained false `
                -o (Join-Path $build "$configuration\$component") --nologo -v q -p:Version=$version -p:ContinuousIntegrationBuild=true
            if ($LASTEXITCODE -ne 0) { throw "dotnet publish Auris.$component ($configuration) failed" }
        }
        # Packages ship on their own (docs/setup/10.1-language-packs.md §10.1), not in the Nexus zip.
        $repoPacks = Join-Path $build "$configuration\Nexus\Packages"
        if (Test-Path $repoPacks) { Remove-Item -Recurse -Force $repoPacks }
    }
}

if ($Stage -contains 'Package') {
foreach ($variant in $variants) {
    if (-not (Test-Path (Join-Path $build "$($variant.Configuration)\Nexus"))) { throw "No build output in $build`: run the Build stage first" }
}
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

# A previous Package run's assets and payload go; Build's output stays.
Get-ChildItem $out -File | Remove-Item -Force
if (Test-Path $payload) { Remove-Item -Recurse -Force $payload }
New-Item -ItemType Directory -Force -Path $payload, (Join-Path $payload 'prereqs') | Out-Null

# --- 3. prerequisites for the full installer (docs/setup/06-prerequisites.md §6) ---------------------------------------------------------------
# Fetched fresh each release (the .NET link always points at the latest 10.0 patch) and refused unless
# Authenticode-signed by Microsoft — nothing unverified goes into the installer.
$prereqs = @(
    @{ Name = 'windowsdesktop-runtime-win-x64.exe'; Url = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe' },
    @{ Name = 'MicrosoftEdgeWebview2Setup.exe'; Url = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' }
)
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
foreach ($p in $prereqs) {
    $target = Join-Path $payload "prereqs\$($p.Name)"
    Write-Host "Downloading $($p.Name)..."
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -Uri $p.Url -OutFile $target -UseBasicParsing
    $signature = Get-AuthenticodeSignature $target
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
        throw "$($p.Name) is not validly signed by Microsoft ($($signature.Status), $($signature.SignerCertificate.Subject))"
    }
}

# --- 4. language packs for the full installer (docs/setup/10.1-language-packs.md §10.1) ----------------------------------------------------------
# The same pick the light installer makes at install time: per language, the newest published pack for this Nexus's
# string contract. Only published packs ship: one still only in the repo is reported, not included.
. (Join-Path $PSScriptRoot 'string-contract.ps1')
$contract = Get-StringContract $repoRoot
. (Join-Path $PSScriptRoot 'state-schema.ps1')
$stateSchemaMajor = Get-StateSchemaMajor $repoRoot
$packages = Join-Path $payload 'packages'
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

# --- 5. installers, once per variant ----------------------------------------------------------------------------
# Each variant's build output is copied into the same stage folders in turn, so the prerequisites and packs above
# serve both.
$iss = Join-Path $repoRoot 'src\Auris.Setup\Auris-Setup.iss'
$common = @("/DAppVersion=$version", "/DNumericVersion=$numericVersion", "/DStringContract=$contract", "/DStateSchemaMajor=$stateSchemaMajor", "/O$out", '/Q')
foreach ($variant in $variants) {
    $configuration = $variant.Configuration
    foreach ($component in 'Service', 'Nexus') {
        $target = Join-Path $payload $component
        if (Test-Path $target) { Remove-Item -Recurse -Force $target }
        Copy-Item -Recurse (Join-Path $build "$configuration\$component") $target
    }

    $serviceZip = Join-Path $out "Auris.Service-$version$($variant.Suffix).zip"
    $nexusZip = Join-Path $out "Auris.Nexus-$version$($variant.Suffix).zip"
    Compress-Archive -Path (Join-Path $payload 'Service\*') -DestinationPath $serviceZip
    Compress-Archive -Path (Join-Path $payload 'Nexus\*') -DestinationPath $nexusZip
    $serviceSha = (Get-FileHash $serviceZip -Algorithm SHA256).Hash.ToLowerInvariant()
    $nexusSha = (Get-FileHash $nexusZip -Algorithm SHA256).Hash.ToLowerInvariant()

    Write-Host "Compiling full installer ($configuration)..."
    & $iscc @common "/DDev=$($variant.Dev)" '/DLight=0' "/DPayloadDir=$payload" $iss
    if ($LASTEXITCODE -ne 0) { throw "ISCC (full, $configuration) failed" }

    Write-Host "Compiling light installer ($configuration)..."
    & $iscc @common "/DDev=$($variant.Dev)" '/DLight=1' "/DServiceSha256=$serviceSha" "/DNexusSha256=$nexusSha" `
        "/DGitHubClientId=$GitHubClientId" $iss
    if ($LASTEXITCODE -ne 0) { throw "ISCC (light, $configuration) failed" }
}

# --- 6. checksums -----------------------------------------------------------------------------------------------
$assets = Get-ChildItem $out -File | Where-Object { $_.Extension -in '.zip', '.exe' } | Sort-Object Name
$sums = $assets | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)" }
[IO.File]::WriteAllLines((Join-Path $out 'SHA256SUMS.txt'), [string[]]$sums, [Text.UTF8Encoding]::new($false))

Write-Host ''
Write-Host "Built in $out" -ForegroundColor Green
$assets | ForEach-Object { '  {0,-45} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB) }
}

# --- 7. release -------------------------------------------------------------------------------------------------
if ($Stage -notcontains 'Release') {
    Write-Host ''
    if ($LocalVersion) { Write-Host 'Local test build: not publishable.' }
    else { Write-Host 'Not published. Re-run with -Publish to create the GitHub release (or -Replace to rebuild an existing one).' }
    return
}

if (& git -C $repoRoot status --porcelain) { throw 'Working tree is not clean; commit before publishing' }
$head = (& git -C $repoRoot rev-parse HEAD).Trim()
& git -C $repoRoot fetch origin --quiet
if (-not (& git -C $repoRoot branch -r --contains $head)) { throw "HEAD $head is not pushed to origin; push before publishing" }

$sumsFile = Join-Path $out 'SHA256SUMS.txt'
if (-not (Test-Path $sumsFile)) { throw "No packaged assets in $out`: run the Package stage first" }
$assets = Get-ChildItem $out -File | Where-Object { $_.Extension -in '.zip', '.exe' } | Sort-Object Name
$files = @($assets.FullName) + $sumsFile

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

$draftArgs = @(if ($Draft) { '--draft' })
# A final release is the repository's Latest; a beta is a pre-release, which GitHub never makes Latest.
# Wrapped in @(): a one-element array returned from an if statement unrolls to a string, which splatting would pass
# character by character (the same trap e0c7760 fixed for the Pod images).
$channelArgs = @(if ($isBeta) { '--prerelease' } else { '--latest' })
& gh release create $tag --repo $repo --target $head @channelArgs @draftArgs --title "Auris $version" `
    --notes-file $notesFile @files
if ($LASTEXITCODE -ne 0) { throw 'gh release create failed' }
if ($Draft) { Write-Host "Draft $tag created for $($head): publish it on GitHub to create the tag" -ForegroundColor Green }
