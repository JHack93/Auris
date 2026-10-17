# Dot-sourced by the release scripts: the state.json schema major Auris Service reads
# (docs/service/03-macro-architecture.md §3.7), from the one place it is declared. Auris Setup migrates up to it.
function Get-StateSchemaMajor([string]$repoRoot) {
    $source = [IO.File]::ReadAllText((Join-Path $repoRoot 'src\Auris.Service\Persistence\PersistenceManager.cs'))
    if ($source -notmatch 'CurrentSchemaVersion = new\((\d+), \d+\);') { throw 'CurrentSchemaVersion not found in PersistenceManager.cs' }
    [int]$Matches[1]
}