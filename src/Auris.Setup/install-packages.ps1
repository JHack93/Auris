<#
    Auris Setup — packages-only update (docs/setup/10.1-language-packs.md §10.1), run elevated by the installer's /PACKAGES mode.

      install-packages.ps1 -Source <folder> -NexusDir <{app}\Nexus> -Contract 4

    Auris Nexus, which has GitHub access, downloads the `packages` release's packages.json and the zips it wants into
    -Source, a folder the user can write; this script runs with an administrator's rights, so it trusts nothing in it:

      - only package types it knows are installed (`language` today); any other entry is ignored;
      - a language pack must be for -Contract (the installed Nexus's string contract) and is installed only when that
        language is already installed — adding languages is not what this mode is for — or is English, which is
        always installed;
      - every zip must match the index's SHA-256 and hold exactly pack.json and strings.json, nothing else, no folders;
      - the pack's own pack.json must name the language and contract the index says.

    Each pack is extracted to a temporary folder first and then swapped in, so a failure leaves the installed one.
    Exit code 0 when every pack it attempted was installed.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$NexusDir,
    [Parameter(Mandatory)][int]$Contract
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$languagesDir = Join-Path $NexusDir 'Packages\Languages'
$allowedEntries = @('pack.json', 'strings.json')

$index = [IO.File]::ReadAllText((Join-Path $Source 'packages.json'), [Text.Encoding]::UTF8) | ConvertFrom-Json
if ($index.format -ne 1) { throw "Unknown packages index format '$($index.format)'" }

# English is always installed (built into Nexus), so its pack is installed even before its folder exists.
$installed = @(@('en') + @(if (Test-Path $languagesDir) { Get-ChildItem $languagesDir -Directory | Where-Object { -not $_.Name.StartsWith('.') } | ForEach-Object { $_.Name.ToLowerInvariant() } }) | Select-Object -Unique)
Write-Output "Installed languages: $($installed -join ', ')"

$picked = @($index.packages |
    Where-Object { $_.type -eq 'language' -and [int]$_.contract -eq $Contract -and $installed -contains "$($_.id)".ToLowerInvariant() } |
    Group-Object id |
    ForEach-Object { $_.Group | Sort-Object { [int]$_.version } -Descending | Select-Object -First 1 })

$failed = 0
foreach ($pack in $picked) {
    $culture = "$($pack.id)"
    try {
        # A culture name, never a path.
        if ($culture -notmatch '^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$') { throw "'$culture' is not a language name" }
        if ("$($pack.asset)" -notmatch '^[A-Za-z0-9._-]+\.zip$') { throw "'$($pack.asset)' is not a package file name" }

        $zip = Join-Path $Source $pack.asset
        if (-not (Test-Path -LiteralPath $zip)) { throw "$($pack.asset) was not downloaded" }
        $sha = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($sha -ne "$($pack.sha256)".ToLowerInvariant()) { throw "$($pack.asset) does not match the packages index" }

        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try {
            $names = @($archive.Entries | ForEach-Object { $_.FullName })
            if ($names.Count -ne $allowedEntries.Count -or ($names | Where-Object { $allowedEntries -notcontains $_ })) {
                throw "$($pack.asset) holds $($names -join ', '), not exactly $($allowedEntries -join ', ')"
            }

            $temp = Join-Path $languagesDir ".new-$culture"
            if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
            New-Item -ItemType Directory -Path $temp | Out-Null
            foreach ($entry in $archive.Entries) {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $temp $entry.FullName))
            }
        }
        finally {
            $archive.Dispose()
        }

        $manifest = [IO.File]::ReadAllText((Join-Path $temp 'pack.json'), [Text.Encoding]::UTF8) | ConvertFrom-Json
        if ("$($manifest.language)" -ne $culture -or [int]$manifest.contract -ne $Contract) {
            Remove-Item -LiteralPath $temp -Recurse -Force
            throw "$($pack.asset)'s pack.json says $($manifest.language), contract $($manifest.contract)"
        }

        $target = Join-Path $languagesDir $culture
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
        Rename-Item -LiteralPath $temp -NewName $culture
        Write-Output "Installed $($pack.asset)"
    }
    catch {
        $failed++
        Write-Error "Package $culture not installed: $($_.Exception.Message)" -ErrorAction Continue
    }
}

if ($picked.Count -eq 0) { Write-Output 'No package to update' }
exit $(if ($failed -gt 0) { 1 } else { 0 })
