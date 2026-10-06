# Dot-sourced by the release scripts: Auris Nexus's string contract (docs/nexus/09-localization.md §9), read from the one
# place it is declared.
function Get-StringContract([string]$repoRoot) {
    $source = [IO.File]::ReadAllText((Join-Path $repoRoot 'src\Auris.Nexus\Resources\StringContract.cs'))
    if ($source -notmatch 'public const int Current = (\d+);') { throw 'StringContract.Current not found in StringContract.cs' }
    [int]$Matches[1]
}
