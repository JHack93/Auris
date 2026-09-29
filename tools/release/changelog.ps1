# Dot-sourced by the release scripts: one version's section of a changelog, used as its GitHub release notes
# (src/Auris.Setup/CLAUDE.md §8). The PC software and the Pod firmware each keep their own changelog, since they are
# versioned separately; both follow Keep a Changelog, with one "## [<version>] ..." heading per release.
#
# -RequireAnchor: the heading must be preceded by '<a id="v<version>"></a>' on its own line, then a blank line. Auris Nexus links
# CHANGELOG.md#v<version> from its Info page, built from its own version, so a release without the anchor would open
# the file at the top instead of at its own section.
function Get-ChangelogSection([string]$path, [string]$version, [switch]$RequireAnchor) {
    $lines = [IO.File]::ReadAllLines($path)
    $heading = '## [' + $version + ']'
    $start = [Array]::FindIndex($lines, [Predicate[string]] { param($l) $l.StartsWith($heading) })
    if ($start -lt 0) { throw "No '$heading' section in ${path}: write this release's changelog before publishing it" }

    if ($RequireAnchor) {
        # A blank line must separate the two: Markdown would otherwise read the heading as part of the HTML block.
        $anchor = '<a id="v' + $version + '"></a>'
        $above = $start - 1
        while ($above -ge 0 -and -not $lines[$above].Trim()) { $above-- }
        if ($above -lt 0 -or $lines[$above].Trim() -ne $anchor) {
            throw "The '$heading' section in ${path} needs '$anchor' above it, followed by a blank line"
        }
    }

    # The section runs to the next release heading (or the anchor above it), or to the link references at the end.
    $body = foreach ($line in $lines[($start + 1)..($lines.Length - 1)]) {
        if ($line.StartsWith('## [') -or $line.StartsWith('<a id="') -or $line -match '^\[[^\]]+\]:\s') { break }
        $line
    }
    $text = ($body -join "`n").Trim()
    if (-not $text) { throw "The '$heading' section in ${path} is empty" }
    $text
}
