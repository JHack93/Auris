<#
    Builds one Auris Pod firmware beta release (docs/pod/07-toolchain-build.md §7.1):

      tools\release\build-pod-release.ps1 -Beta 1            build into artifacts\pod-release\<version>-beta.<n>\
      tools\release\build-pod-release.ps1 -Beta 1 -Publish   ...then create the GitHub pre-release with gh
      tools\release\build-pod-release.ps1 -Beta 1 -Replace   ...or rebuild an EXISTING release in place

    The firmware version comes from src/Auris.Pod/src/pod_version.h and nowhere else; it is what the Pod reports in
    its Handshake and carries no pre-release marker. "beta.N" exists only on GitHub, in the tag
    (pod-v<version>-beta.<N>) and the file name, to tell successive builds of one version apart. The pod- prefix
    keeps these tags apart from the app's v<version> ones (docs/setup/02-versioning.md §2).

    Always a clean Release build in its own folder: a developer's src/Auris.Pod/build is never used or touched.
    -Publish and -Replace are outward-facing: run only on the user's explicit go-ahead.

    -Dev builds the Dev-Release: the same optimised build with the developer tools compiled in (POD_DEV_TOOLS, the
    render benchmark). Its tag and file name carry "-dev" (pod-v<version>-dev-beta.<N>). Without -Dev the tools are
    compiled out explicitly, whatever the CMake default.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateRange(1, 999)][int]$Beta,
    [switch]$Dev,
    [switch]$Publish,
    [switch]$Replace
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$repo = 'JHack93/Auris'
$podRoot = Join-Path $repoRoot 'src\Auris.Pod'
# Toolchain locations: docs/pod/07-toolchain-build.md §7. The same layout under <ProgramFiles> on the main dev machine and
# under <ProgramFiles> on one without a D: software drive; the first that exists wins.
function Find-Tool([string]$relative) {
    foreach ($root in '<ProgramFiles>', '<ProgramFiles>') {
        $path = Join-Path $root $relative
        if (Test-Path $path) { return $path }
    }
    throw "$relative not found under <ProgramFiles> or <ProgramFiles> (docs/pod/07-toolchain-build.md §7)"
}
$vcvars = Find-Tool 'Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvarsall.bat'
$armBin = Find-Tool 'xpack-arm-none-eabi-gcc-15.2.1-1.1\bin'
$picotool = Find-Tool 'RaspberryPi\picotool-2.3.1'
$picoSdk = Find-Tool 'RaspberryPi\pico-sdk'

# --- 1. version -------------------------------------------------------------------------------------------------
$header = [IO.File]::ReadAllText((Join-Path $podRoot 'src\pod_version.h'))
$parts = foreach ($name in 'MAJOR', 'MINOR', 'PATCH') {
    if ($header -notmatch "#define AURIS_POD_FIRMWARE_$name (\d+)") { throw "AURIS_POD_FIRMWARE_$name not found in pod_version.h" }
    $Matches[1]
}
$version = $parts -join '.'
$label = if ($Dev) { "$version-dev-beta.$Beta" } else { "$version-beta.$Beta" }
$devTools = if ($Dev) { 'ON' } else { 'OFF' }
# Only a Dev-Release runs above the RP2350's rated 150 MHz (src/Auris.Pod/CLAUDE.md 7.2).
$clockMhz = if ($Dev) { '220' } else { '150' }
$tag = "pod-v$label"
Write-Host "Auris Pod $version ($tag)" -ForegroundColor Cyan

# The release notes are this version's section of the firmware's own changelog (it is versioned apart from the PC
# software), checked before anything is built. The fixed line after it says how to install.
. (Join-Path $PSScriptRoot 'changelog.ps1')
$notes = (Get-ChangelogSection (Join-Path $podRoot 'CHANGELOG.md') $version $tag) + "`n`n---`n" +
    "Beta firmware for Auris Pod (reports version $version)$(if ($Dev) { ', Dev-Release: developer tools included' }). " +
    'Flash by holding BOOTSEL while plugging the Pod in, then copying the .uf2 onto the RP2350 drive.'
# Through a file, not an argument: Windows PowerShell 5.1 mangles double quotes inside a native command's arguments
# (root CLAUDE.md §7), and a changelog is full of them. UTF-8 without a BOM, which gh would otherwise publish.
$notesFile = Join-Path ([IO.Path]::GetTempPath()) "auris-notes-$tag.md"
[IO.File]::WriteAllText($notesFile, $notes, [Text.UTF8Encoding]::new($false))

if ($Publish -and $Replace) { throw '-Publish and -Replace are exclusive' }
$ErrorActionPreference = 'Continue'
& gh release view $tag --repo $repo *> $null
$exists = $LASTEXITCODE -eq 0
$ErrorActionPreference = 'Stop'
$global:LASTEXITCODE = 0
if ($exists -and -not $Replace) { throw "Release $tag already exists on GitHub; use the next -Beta, or -Replace it" }
if ($Replace -and -not $exists) { throw "Release $tag does not exist; nothing to replace (use -Publish)" }

$out = Join-Path $repoRoot "artifacts\pod-release\$label"
$build = Join-Path $out 'build'
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force -Path $build | Out-Null

# --- 2. build ---------------------------------------------------------------------------------------------------
# A real multi-line script, not one cmd /c line: %PATH% on a single line expands before vcvarsall's additions
# (docs/pod/07-toolchain-build.md §7).
$script = Join-Path $out 'build.cmd'
[IO.File]::WriteAllText($script, @"
@echo off
call "$vcvars" x64 >nul || exit /b 1
set PATH=$armBin;$picotool;%PATH%
set PICO_SDK_PATH=$picoSdk
set picotool_DIR=$picotool
cmake -G Ninja -S "$podRoot" -B "$build" -DCMAKE_BUILD_TYPE=Release -DPOD_DEV_TOOLS=$devTools -DPOD_SYS_CLK_MHZ=$clockMhz || exit /b 1
cmake --build "$build" || exit /b 1
"@, [Text.Encoding]::ASCII)
Write-Host 'Building firmware (clean, Release)...'
# vcvarsall writes harmless notices to stderr (a missing vswhere), which Stop would turn into a failure: the build
# is judged by its exit code, with both streams merged inside cmd and kept as a log.
$log = Join-Path $out 'build.log'
$ErrorActionPreference = 'Continue'
& cmd.exe /c "`"$script`" > `"$log`" 2>&1"
$code = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
if ($code -ne 0) { Get-Content $log -Tail 30; throw "Firmware build failed (exit $code); full log in $log" }

$uf2 = Join-Path $out "Auris.Pod-$label.uf2"
Copy-Item (Join-Path $build 'auris_pod.uf2') $uf2

# --- 3. checksums -----------------------------------------------------------------------------------------------
$sums = Join-Path $out 'SHA256SUMS.txt'
[IO.File]::WriteAllText($sums, "$((Get-FileHash $uf2 -Algorithm SHA256).Hash.ToLowerInvariant())  $(Split-Path $uf2 -Leaf)`n",
    [Text.UTF8Encoding]::new($false))

Write-Host ''
Write-Host "Built in $out" -ForegroundColor Green
'  {0,-40} {1,8:N1} KB' -f (Split-Path $uf2 -Leaf), ((Get-Item $uf2).Length / 1KB)

# --- 4. publish -------------------------------------------------------------------------------------------------
if (-not ($Publish -or $Replace)) {
    Write-Host ''
    Write-Host 'Not published. Flash it and check it first, then re-run with -Publish (or -Replace).'
    return
}

if (& git -C $repoRoot status --porcelain) { throw 'Working tree is not clean; commit before publishing' }
$head = (& git -C $repoRoot rev-parse HEAD).Trim()
& git -C $repoRoot fetch origin --quiet
if (-not (& git -C $repoRoot branch -r --contains $head)) { throw "HEAD $head is not pushed to origin; push before publishing" }

if ($Replace) {
    & gh release upload $tag --repo $repo --clobber $uf2 $sums
    if ($LASTEXITCODE -ne 0) { throw 'gh release upload failed' }
    & git -C $repoRoot tag -f $tag $head
    if ($LASTEXITCODE -ne 0) { throw "git tag -f $tag failed" }
    & git -C $repoRoot push -f origin "refs/tags/$tag"
    if ($LASTEXITCODE -ne 0) { throw "force-push of tag $tag failed" }
    & gh release edit $tag --repo $repo --notes-file $notesFile
    if ($LASTEXITCODE -ne 0) { throw 'gh release edit failed' }
    Write-Host "Replaced the assets of $tag and its notes; tag moved to $head" -ForegroundColor Green
    return
}

& gh release create $tag --repo $repo --target $head --prerelease --title "Auris Pod $label" `
    --notes-file $notesFile $uf2 $sums
if ($LASTEXITCODE -ne 0) { throw 'gh release create failed' }
