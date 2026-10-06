<#
    Auris Setup — picks the language packs a Nexus build can use (docs/setup/10.1-language-packs.md §10.1).

      language-packs.ps1 -IndexPath packages.json -Contract 4 -OutFile packs.tsv

    Reads the index of the `packages` release (tools/release/publish-packages.ps1 writes it) and keeps, among its
    packages of type `language`, for each language the highest version written for string contract -Contract — the
    one this Nexus accepts (docs/nexus/09-localization.md §9). Writes one line per language, tab-separated, for the
    installer to parse without a JSON reader of its own:

      culture <TAB> nativeName <TAB> version <TAB> asset <TAB> sha256

    Used by the light installer at install time, and by tools/release/build-release.ps1 when it embeds packs in the
    full installer, so both pick the same way.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$IndexPath,
    [Parameter(Mandatory)][int]$Contract,
    [Parameter(Mandatory)][string]$OutFile
)

$ErrorActionPreference = 'Stop'

$index = [IO.File]::ReadAllText($IndexPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
if ($index.format -ne 1) { throw "Unknown packages index format '$($index.format)'" }

$lines = @($index.packages |
    Where-Object { $_.type -eq 'language' -and [int]$_.contract -eq $Contract } |
    Group-Object id |
    ForEach-Object { $_.Group | Sort-Object { [int]$_.version } -Descending | Select-Object -First 1 } |
    Sort-Object id |
    ForEach-Object { ($_.id, $_.name, $_.version, $_.asset, $_.sha256.ToLowerInvariant()) -join "`t" })

# With a BOM, deliberately: Inno's TStringList.LoadFromFile reads UTF-8 only when marked, and native language names
# are rarely ASCII.
[IO.File]::WriteAllLines($OutFile, [string[]]$lines, [Text.UTF8Encoding]::new($true))
Write-Output "$($lines.Count) language pack(s) for string contract $Contract"
$lines | ForEach-Object { Write-Output "  $_" }
