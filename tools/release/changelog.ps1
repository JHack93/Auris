# Dot-sourced by the release scripts: one version's section of a changelog, used as its GitHub release notes
# (src/Auris.Setup/CLAUDE.md §8). The PC software and the Pod firmware each keep their own changelog, since they are
# versioned separately; both follow Keep a Changelog, with one "## [<version>] ..." heading per release.
function Get-ChangelogSection([string]$path, [string]$version) {
    $lines = [IO.File]::ReadAllLines($path)
    $heading = '## [' + $version + ']'
    $start = [Array]::FindIndex($lines, [Predicate[string]] { param($l) $l.StartsWith($heading) })
    if ($start -lt 0) { throw "No '$heading' section in ${path}: write this release's changelog before publishing it" }

    # The section runs to the next release heading, or to the link references at the end of the file.
    $body = foreach ($line in $lines[($start + 1)..($lines.Length - 1)]) {
        if ($line.StartsWith('## [') -or $line -match '^\[[^\]]+\]:\s') { break }
        $line
    }
    $text = ($body -join "`n").Trim()
    if (-not $text) { throw "The '$heading' section in ${path} is empty" }
    $text
}
