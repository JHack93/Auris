# Dot-sourced by the release scripts: one version's section of a changelog, used as its GitHub release notes
# (docs/setup/08-release-pipeline.md §8). The PC software and the Pod firmware each keep their own changelog, since they are
# versioned separately; both follow Keep a Changelog, with one "## [<version>] ..." heading per release.
#
# -RequireAnchor: the heading must be preceded by '<a id="v<version>"></a>' on its own line, then a blank line. Auris Nexus links
# CHANGELOG.md#v<version> from its Info page, built from its own version, so a release without the anchor would open
# the file at the top instead of at its own section.
#
# $tag is the release's git tag (v<version>, or pod-v<label> for the firmware), which the version's link reference
# and the [Unreleased] compare link must name.
function Get-ChangelogSection([string]$path, [string]$version, [string]$tag, [switch]$RequireAnchor) {
    $lines = [IO.File]::ReadAllLines($path)
    $heading = '## [' + $version + ']'
    $start = [Array]::FindIndex($lines, [Predicate[string]] { param($l) $l.StartsWith($heading) })
    if ($start -lt 0) { throw "No '$heading' section in ${path}: write this release's changelog before publishing it" }

    # Keep a Changelog: the bracketed version in a heading is a link only with a matching reference at the end of
    # the file; without it the heading renders as plain "[x.y.z]" text. It must point at this release's tag, and
    # [Unreleased] must compare from it — otherwise it goes on listing what this release already shipped.
    $reference = '[' + $version + ']: '
    $versionLink = $lines | Where-Object { $_.StartsWith($reference) } | Select-Object -First 1
    if (-not $versionLink) {
        throw "No '$reference<release URL>' link reference in ${path}: add it beside the others at the end"
    }
    if (-not $versionLink.EndsWith("/releases/tag/$tag")) {
        throw "'$versionLink' in ${path} does not point at this release's tag, $tag"
    }
    $unreleasedLink = $lines | Where-Object { $_.StartsWith('[Unreleased]: ') } | Select-Object -First 1
    if (-not $unreleasedLink -or -not $unreleasedLink.EndsWith("/compare/$tag...HEAD")) {
        throw "[Unreleased] in ${path} must compare from this release: '[Unreleased]: .../compare/$tag...HEAD'"
    }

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
