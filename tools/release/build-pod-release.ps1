<#
    Builds one Auris Pod firmware release (docs/pod/07-toolchain-build.md §7.1):

      tools\release\build-pod-release.ps1                    build a final release into artifacts\pod-release\<version>\
      tools\release\build-pod-release.ps1 -Publish           ...then create the GitHub release with gh
      tools\release\build-pod-release.ps1 -Replace           ...or rebuild an EXISTING release in place
      tools\release\build-pod-release.ps1 -Beta 1 [...]      the optional beta instead: a GitHub pre-release
      tools\release\build-pod-release.ps1 -Local             local test build into artifacts\pod-release\<version>-local\:
                                                             no changelog or GitHub checks, never published

    The firmware version comes from src/Auris.Pod/src/pod_version.h and nowhere else; it is what the Pod reports in
    its Handshake and carries no pre-release marker. A final release is tagged pod-v<version> and its image named
    Auris.Pod-<version>.uf2. A beta, for a build carrying untested or unfinished work, adds "-beta.N" to the tag and
    the file name only, to tell successive builds of one version apart; a version's final release outranks its betas.
    The pod- prefix keeps these tags apart from the app's v<version> ones (docs/setup/02-versioning.md §2).

    Always a clean Release build in its own folder: a developer's src/Auris.Pod/build is never used or touched.
    -Publish and -Replace are outward-facing: run only on the user's explicit go-ahead.

    From 1.0 a release carries the normal image only (developer tools compiled out explicitly, whatever the CMake
    default): Auris.Pod-<version>.uf2. A -Local build also builds the Dev-Release (POD_DEV_TOOLS, the render
    benchmark), Auris.Pod-<version>-dev-local.uf2, since that is how it is now obtained. Releases from 0.7.0 to
    1.0.0-beta.1 carried both; up to 0.6.0 the Dev-Release alone, under a pod-v<version>-dev-beta.<N> tag. Auris Nexus
    reads every layout by the image's name.
#>
[CmdletBinding(DefaultParameterSetName = 'Release')]
param(
    [Parameter(ParameterSetName = 'Release')][ValidateRange(1, 999)][int]$Beta,
    [Parameter(Mandatory, ParameterSetName = 'Local')][switch]$Local,
    [Parameter(ParameterSetName = 'Release')][switch]$Publish,
    [Parameter(ParameterSetName = 'Release')][switch]$Replace
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$repo = 'JHack93/Auris'
$podRoot = Join-Path $repoRoot 'src\Auris.Pod'
# Toolchain discovery (docs/pod/07-toolchain-build.md §7): each tool is found the standard way for it, never by a
# machine's folder names, and a release is refused unless every version is the validated one.
function Stop-Toolchain([string]$message) { throw "$message (docs/pod/07-toolchain-build.md §7)" }
function Get-ToolDir([string]$envName, [string]$exe) {
    $fromEnv = [Environment]::GetEnvironmentVariable($envName)
    if ($fromEnv) {
        foreach ($dir in $fromEnv, (Join-Path $fromEnv 'bin')) {
            if (Test-Path (Join-Path $dir $exe)) { return (Resolve-Path $dir).Path }
        }
        Stop-Toolchain "$envName is '$fromEnv' but holds no $exe"
    }
    $command = Get-Command $exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $command) { Stop-Toolchain "$exe not found: put it on PATH or set $envName" }
    return Split-Path $command.Source
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { Stop-Toolchain 'Visual Studio Installer (vswhere.exe) not found' }
$vcvars = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
    -find 'VC\Auxiliary\Build\vcvarsall.bat' | Select-Object -First 1
if (-not $vcvars) { Stop-Toolchain 'No Visual Studio with the C++ x64 build tools found' }

$armBin = Get-ToolDir 'PICO_TOOLCHAIN_PATH' 'arm-none-eabi-gcc.exe'
$armVersion = & (Join-Path $armBin 'arm-none-eabi-gcc.exe') -dumpversion
if ($armVersion -ne '15.2.1') { Stop-Toolchain "arm-none-eabi-gcc $armVersion in $armBin, expected 15.2.1" }

# picotool's prebuilt release keeps its CMake package beside the executable, so one folder serves PATH and
# picotool_DIR; a picotool_DIR set elsewhere (a source install's lib\cmake\picotool) is passed through as it is.
$picotool = if ($env:picotool_DIR -and (Test-Path (Join-Path $env:picotool_DIR 'picotool.exe'))) {
    (Resolve-Path $env:picotool_DIR).Path
} else {
    $command = Get-Command 'picotool.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $command) { Stop-Toolchain 'picotool.exe not found: put it on PATH or set picotool_DIR' }
    Split-Path $command.Source
}
$picotoolPackage = if ($env:picotool_DIR) { $env:picotool_DIR } else { $picotool }
$picotoolVersion = & (Join-Path $picotool 'picotool.exe') version
if ($picotoolVersion -notmatch '^picotool v2\.3\.1\b') { Stop-Toolchain "'$picotoolVersion' in $picotool, expected picotool v2.3.1" }

$picoSdk = $env:PICO_SDK_PATH
if (-not $picoSdk -or -not (Test-Path (Join-Path $picoSdk 'pico_sdk_version.cmake'))) {
    Stop-Toolchain "PICO_SDK_PATH ('$picoSdk') does not point at a pico-sdk"
}
$sdkCmake = [IO.File]::ReadAllText((Join-Path $picoSdk 'pico_sdk_version.cmake'))
$sdkVersion = foreach ($name in 'MAJOR', 'MINOR', 'REVISION') {
    if ($sdkCmake -notmatch "set\(PICO_SDK_VERSION_$name (\d+)\)") { Stop-Toolchain "PICO_SDK_VERSION_$name not found in $picoSdk" }
    $Matches[1]
}
$sdkVersion = $sdkVersion -join '.'
if ($sdkVersion -ne '2.3.1') { Stop-Toolchain "pico-sdk $sdkVersion at $picoSdk, expected 2.3.1" }
Write-Host "Toolchain: arm-none-eabi-gcc $armVersion, picotool 2.3.1, pico-sdk $sdkVersion"

# --- 1. version -------------------------------------------------------------------------------------------------
$header = [IO.File]::ReadAllText((Join-Path $podRoot 'src\pod_version.h'))
$parts = foreach ($name in 'MAJOR', 'MINOR', 'PATCH') {
    if ($header -notmatch "#define AURIS_POD_FIRMWARE_$name (\d+)") { throw "AURIS_POD_FIRMWARE_$name not found in pod_version.h" }
    $Matches[1]
}
$version = $parts -join '.'
# The suffix of the tag, the output folder and the image names: none for a final release.
$suffix = if ($Local) { '-local' } elseif ($Beta) { "-beta.$Beta" } else { '' }
$label = "$version$suffix"
# Both variants run at 220 MHz; passed explicitly so a stale cache never decides it (docs/pod/07-toolchain-build.md §7.2).
$clockMhz = '220'
$tag = "pod-v$label"
Write-Host "Auris Pod $version $(if ($Local) { '- local test build' } else { "($tag)" })" -ForegroundColor Cyan

if (-not $Local) {
    # The release notes are this version's section of the firmware's own changelog (it is versioned apart from the PC
    # software), checked before anything is built. The fixed line after it says how to install.
    . (Join-Path $PSScriptRoot 'changelog.ps1')
    $notes = (Get-ChangelogSection (Join-Path $podRoot 'CHANGELOG.md') $version $tag) + "`n`n---`n" +
        "$(if ($Beta) { 'Beta firmware' } else { 'Firmware' }) for Auris Pod (reports version $version). " +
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
    if ($exists -and -not $Replace) { throw "Release $tag already exists on GitHub; use the next -Beta, -Replace it, or bump pod_version.h" }
    if ($Replace -and -not $exists) { throw "Release $tag does not exist; nothing to replace (use -Publish)" }
}

$out = Join-Path $repoRoot "artifacts\pod-release\$label"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force -Path $out | Out-Null

# --- 2. build, once per variant ---------------------------------------------------------------------------------
$variants = @(@{ Name = 'normal'; Suffix = ''; DevTools = 'OFF' }) + @(if ($Local) { @{ Name = 'dev'; Suffix = '-dev'; DevTools = 'ON' } })
# Always an array: with one variant (every release from 1.0) a bare foreach yields a single string, which @images
# then splats character by character, handing gh 'D' as an asset (found publishing 1.1.0).
$images = @(foreach ($variant in $variants) {
    # A real multi-line script, not one cmd /c line: %PATH% on a single line expands before vcvarsall's additions
    # (docs/pod/07-toolchain-build.md §7).
    $build = Join-Path $out "build-$($variant.Name)"
    $script = Join-Path $out "build-$($variant.Name).cmd"
    [IO.File]::WriteAllText($script, @"
@echo off
call "$vcvars" x64 >nul || exit /b 1
set PATH=$armBin;$picotool;%PATH%
set PICO_SDK_PATH=$picoSdk
set picotool_DIR=$picotoolPackage
cmake -G Ninja -S "$podRoot" -B "$build" -DCMAKE_BUILD_TYPE=Release -DPOD_DEV_TOOLS=$($variant.DevTools) -DPOD_SYS_CLK_MHZ=$clockMhz || exit /b 1
cmake --build "$build" || exit /b 1
"@, [Text.Encoding]::ASCII)
    Write-Host "Building firmware (clean, Release, $($variant.Name))..."
    # vcvarsall writes harmless notices to stderr (a missing vswhere), which Stop would turn into a failure: the build
    # is judged by its exit code, with both streams merged inside cmd and kept as a log.
    $log = Join-Path $out "build-$($variant.Name).log"
    $ErrorActionPreference = 'Continue'
    & cmd.exe /c "`"$script`" > `"$log`" 2>&1"
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($code -ne 0) { Get-Content $log -Tail 30; throw "Firmware build failed (exit $code); full log in $log" }

    $uf2 = Join-Path $out "Auris.Pod-$version$($variant.Suffix)$suffix.uf2"
    Copy-Item (Join-Path $build 'auris_pod.uf2') $uf2
    $uf2
})

# The images carry third-party code whose licences ask for their notices to travel with the binary (NOTICE at the
# repository root); the file goes out with every release beside the images.
$notices = Join-Path $out 'THIRD-PARTY-NOTICES.md'
Copy-Item (Join-Path $repoRoot 'src\Auris.Pod\THIRD-PARTY-NOTICES.md') $notices

# --- 3. checksums -----------------------------------------------------------------------------------------------
$sums = Join-Path $out 'SHA256SUMS.txt'
$lines = $images | ForEach-Object { "$((Get-FileHash $_ -Algorithm SHA256).Hash.ToLowerInvariant())  $(Split-Path $_ -Leaf)`n" }
[IO.File]::WriteAllText($sums, -join $lines, [Text.UTF8Encoding]::new($false))

Write-Host ''
Write-Host "Built in $out" -ForegroundColor Green
$images | ForEach-Object { '  {0,-40} {1,8:N1} KB' -f (Split-Path $_ -Leaf), ((Get-Item $_).Length / 1KB) }

# --- 4. publish -------------------------------------------------------------------------------------------------
if ($Local) {
    Write-Host ''
    Write-Host 'Local test build: not publishable.'
    return
}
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
    & gh release upload $tag --repo $repo --clobber @images $notices $sums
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

# Never Latest: that label belongs to the PC software's releases. A beta is a pre-release besides.
# Wrapped in @(): a lone string would be splatted character by character, as the images were.
$channelArgs = @(if ($Beta) { '--prerelease' } else { '--latest=false' })
& gh release create $tag --repo $repo --target $head @channelArgs --title "Auris Pod $label" `
    --notes-file $notesFile @images $notices $sums
if ($LASTEXITCODE -ne 0) { throw 'gh release create failed' }
