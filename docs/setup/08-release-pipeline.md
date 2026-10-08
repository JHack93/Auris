# 8. Release Pipeline

`tools/release/build-release.ps1` (PowerShell), run by hand; output in `artifacts/release/<version>/` (git-ignored). Pod firmware has its own script, `build-pod-release.ps1` ([pod §7.1](../pod/07-toolchain-build.md)); language packs `publish-packages.ps1` ([§10.1](10.1-language-packs.md)).

1. Read the version from `Directory.Build.props`. Refuse if the tag already exists, or if `CHANGELOG.md` has no section for it; no `[<version>]:` link reference at the end pointing at this tag (without it the heading renders as plain text); an `[Unreleased]` compare link not starting from this tag; or no `<a id="v<version>"></a>` anchor (own line, then a blank line, above the heading), which Auris Nexus's Info page links to ([nexus §5.8](../nexus/05-screens.md)).
2. For each variant in turn, normal then Dev ([§2](02-versioning.md)): `dotnet publish` Service and Nexus with `-c Release` or `-c Dev-Release`, zip them and compile both installers with `/DDev=0` or `1`; `-r win-x64 --self-contained false` (the RID drops other platforms' native files; as of 0.8.0-beta.1, zips ≈ 1.5 MB Service, 8.4 MB Nexus; full installer ≈ 66 MB, mostly the bundled .NET Desktop Runtime; light ≈ 2 MB).
3. Write `SHA256SUMS.txt` over every zip and installer of both variants.
4. The installers are compiled with `ISCC`, passed the version, the variant and the zips' hashes. `ISCC.exe` is taken from `PATH`, else from Inno Setup 6's uninstall entry (`InstallLocation`, per-user or machine-wide); no machine's folder is written in the script.
5. **Signing** — optional step, disabled for now ([§9](09-code-signing.md)).
6. `gh release create <tag> --prerelease` with all assets — **only after explicit confirmation from the user**, as with commits: publishing is outward-facing.

**Release notes come from the changelogs.** PC software and Pod firmware version apart, so each has its own Keep a Changelog file, written for users: `CHANGELOG.md` (Service, Nexus, Setup) and `src/Auris.Pod/CHANGELOG.md`. Each release script takes its version's section (`tools/release/changelog.ps1`) as the notes, plus a fixed install line, and refuses to build without one. A section may end with `### Known issues` (bugs found and not yet fixed — never missing features); an issue stays listed until the release that fixes it, where it moves to Fixed. Notes go to `gh` through a file (`--notes-file`): Windows PowerShell 5.1 mangles double quotes inside native-command arguments.

**Switches**:
- `-Replace` rebuilds a release that **already exists**, in place: every asset re-uploaded, notes rewritten, the tag force-moved to the commit they were built from. Same page and URL.
- `-LocalVersion <X.Y.Z-beta.N>` (2026-10-04) builds both installers under another version, with no changelog or tag checks, and can never publish: two such builds are how upgrades and updates are tested on a real PC. Its light installer looks for a release of that version, so only the full one is usable.

Moving this to a GitHub Actions workflow becomes necessary when signing moves to SignPath ([§9](09-code-signing.md)), which only signs CI-built artifacts.
