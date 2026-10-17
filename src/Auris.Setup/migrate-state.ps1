<#
    Auris Setup — brings state.json up to the schema major this version's Auris Service reads
    (docs/service/03-macro-architecture.md §3.7 gives major migrations to the installer; docs/setup/05-install-steps.md §5
    says when it runs). Called by Auris-Setup.iss with Service stopped; also runnable by hand from an elevated PowerShell:

      migrate-state.ps1 -ExpectedMajor <N> [-DataDir <path>]

    One step per major, N -> N+1, chained from the stored major, so an upgrade that skipped releases still works. A step
    is written once and never edited, and writes exactly N+1.0: the minor resets, Service's lenient reader fills newer
    minors. Safe to retry: each step's file is swapped in with a backup in one call, so an interruption leaves the old
    file or the new one, never half of either. No file, the same major or a newer one (a downgrade, which Service refuses
    at startup): nothing to do. An unreadable file is left to Service, which quarantines it.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$ExpectedMajor,
    [string]$DataDir = (Join-Path $env:ProgramData 'Auris')
)

$ErrorActionPreference = 'Stop'
$StateFile = Join-Path $DataDir 'state.json'
$Utf8 = New-Object System.Text.UTF8Encoding $false

function Get-SchemaMajor([string]$Json) {
    $version = (ConvertFrom-Json $Json).schemaVersion
    if ($version -is [int] -or $version -is [long]) { return [int]$version } # schema 1's flat integer
    if ("$version" -match '^(\d+)\.\d+$') { return [int]$Matches[1] }
    throw "schemaVersion '$version' is not Major.Minor"
}

# Rewrites only the top-level version (Service writes it first), leaving every other byte as Service wrote it.
function Set-SchemaMajor([string]$Json, [int]$Major) {
    $regex = [regex]'"schemaVersion"\s*:\s*(?:"\d+\.\d+"|\d+)'
    if (-not $regex.IsMatch($Json)) { throw 'schemaVersion not found' }
    $regex.Replace($Json, ('"schemaVersion": "{0}.0"' -f $Major), 1)
}

# Key N migrates major N to N+1. Never edit a step once released: an installed PC may still need it as written.
$Steps = @{
    # 2 -> 3 (1.0): no shape change, the cut-off from the 0.x betas.
    2 = { param([string]$Json) Set-SchemaMajor $Json 3 }
}

if (-not (Test-Path -LiteralPath $StateFile)) {
    'No state.json: nothing to migrate.'
    return
}

$json = [IO.File]::ReadAllText($StateFile)
try {
    $major = Get-SchemaMajor $json
} catch {
    "state.json is unreadable ($($_.Exception.Message)); left for Auris Service, which quarantines it."
    return
}
if ($major -ge $ExpectedMajor) {
    "state.json is at schema major ${major}: nothing to migrate."
    return
}

while ($major -lt $ExpectedMajor) {
    $step = $Steps[$major]
    if ($null -eq $step) { throw "There is no migration from state.json schema major $major. A clean install starts with empty data." }
    $json = & $step $json
    $next = Get-SchemaMajor $json
    if ($next -ne $major + 1) { throw "The migration from schema major $major wrote major $next." }

    $temp = "$StateFile.new"
    $backup = "$StateFile.v$major.bak"
    [IO.File]::WriteAllText($temp, $json, $Utf8)
    # Replace keeps the original's ACL, which a new file in its place would not.
    [IO.File]::Replace($temp, $StateFile, $backup)
    "Migrated state.json from schema major $major to $next; the old file is $(Split-Path $backup -Leaf)."
    $major = $next
}