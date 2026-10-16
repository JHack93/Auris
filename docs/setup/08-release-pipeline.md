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
- `-Stage Build|Package|Release` (2026-10-16) runs only some stages, so CI can make each its own step (and signing can go between them, [§9](09-code-signing.md)). **Build** runs `dotnet publish` for both variants into `artifacts/release/<version>/build/<configuration>/`; **Package** fetches the prerequisites and packs, zips, compiles the installers and writes the checksums from that build output; **Release** is step 6 and runs only with `-Publish` or `-Replace`. With no `-Stage`, Build and Package run, plus Release when `-Publish` or `-Replace` is given — the same as before the split. Every stage repeats the version and changelog checks, and a later stage refuses to run without the earlier one's output. Verified 2026-10-16: a Build-then-Package run matched a single run of the old script entry for entry in all four zips and the whole installer payload; the installers differ only in Inno's embedded timestamps and the zips' hashes.
- `-LocalVersion <X.Y.Z-beta.N>` (2026-10-04) builds both installers under another version, with no changelog or tag checks, and can never publish: two such builds are how upgrades and updates are tested on a real PC. Its light installer looks for a release of that version, so only the full one is usable.

- `-Draft` (with `-Publish`, 2026-10-16) creates the release as a draft: no tag exists until the owner publishes it on GitHub.

## 8.1 CI

`.github/workflows/release.yml` runs the same script on `windows-latest`, needed because SignPath ([§9](09-code-signing.md)) only signs CI-built artifacts. Started by hand only (`workflow_dispatch`), one step per stage, with Windows PowerShell 5.1 as locally. Its token is the workflow's own `GITHUB_TOKEN` (`contents: write`). Inno Setup is installed at a pinned version from its publisher's GitHub release and refused unless Authenticode-signed by that publisher; Chocolatey lagged behind (6.7.1 when 6.7.3 was current). Inputs:
- **`draft`** off: the assets are only kept as a workflow artifact. On: `-Publish -Draft`, so publishing stays the owner's click on GitHub — the go-ahead rule above still holds.
- **`local_version`**: passed as `-LocalVersion`, for a test build that can never publish, e.g. to compare a CI build with a local build of the same commit.

Compared 2026-10-16 (commit `9b8b24e`, run 38877006189, about 4 minutes): every third-party file in the four zips is byte-identical to a local build. Auris's own `.dll`/`.exe`/`.pdb` differ by the PDB path embedded at build time (the checkout folder), and `Auris.Nexus.staticwebassets.endpoints.json` by `Last-Modified` values taken from source files' timestamps. The first also puts the building machine's repo path inside every released binary; see [§10](10-open-items.md).
