# First public release (1.0.0) — plan and handover

Belongs to: [root §9](../root/09-open-items.md) (going public), [setup §8–§10](../setup/08-release-pipeline.md) (CI, signing, migration), [service §3.7](../service/03-macro-architecture.md) and [§16](../service/16-pod-protocol.md) (schema and protocol bumps), [setup §10.1](../setup/10.1-language-packs.md) (packs).

State on 2026-10-15: last releases PC `v0.14.2-beta.1`, Pod `pod-v0.14.1-beta.1`; protocol 6, `state.json` schema 2.3, string contract 5. Licence done (GPL-3.0-or-later, commit `9af1fcc`, [root §6](../root/06-repository-structure.md)). History rewritten and force-pushed the same day: no work email, personal email replaced by the GitHub noreply address, no machine paths from either PC.

State on 2026-10-16: the clean-machine install test passed (`45986d7`). `37bb3a1` adds a `connection-rejected` pipe event so Nexus says why a non-console session (RDP, Hyper-V Enhanced Session) is refused; it adds one key to string contract 5 and is unreleased. The work PC's clone is cleaned of the old history (branches, stash and tags moved to the rewritten commits).

## Next session

The user's decision: prepare everything that does not need the repo to be public; going public waits for the GitHub Support purge. In order:
1. CI step 1, then step 2 (below), stopping for review after step 2.
2. A plan for the 1.0 change, for the user's go-ahead before any code.
3. Public-facing files (README, `SECURITY.md`, issue templates, docs read-through) and the code-signing policy text SignPath will ask for (CI step 4).

The Hyper-V VM `Auris-CleanInstall` on the work PC has a checkpoint "Clean Windows 11 (no Auris, no .NET)" for the 0.x → 1.0 upgrade test. Sign in at the console, not through Enhanced Session.

## Decided with the user (2026-10-15)

- **1.0.0 is a settling release, not a shape change**: the ecosystem as it is counts as the first release. It ships as a public **`1.0.0-beta.1`** first, then `1.0.0`. Pod and PC both go to 1.0.
- **Cut-off from the 0.x betas by bumping, not by changing shapes**:
  - **USB `protocol_version` 6 → 7** with no wire change. A 0.x Pod then shows as incompatible and Nexus offers the update (enter-loader works at any protocol version, [service §23](../service/23-pod-firmware-update.md)); a 1.0 Pod on a 0.x PC says to update the PC. Needs a line in service §16 next to the earlier bumps ("1.0 cut-off, no shape change").
  - **`state.json` schema major 2 → 3** with no shape change, through the first real installer migration (below). Data is **kept**, not wiped.
  - **String contract 5 → 6**, all language packs republished under it at `version: 1`. The old packs stay in the `packages` release for 0.x installers.
  - The Nexus↔Service pipe is not bumped: both always ship in one installer.
- **Migration mechanism in Auris Setup** (service §3.7 already gives it to the installer; Service stays fail-fast):
  - One step per major, `N → N+1`, each written once and never edited; Setup **chains** them from the stored major to the current one, so skipped releases work.
  - A step writes exactly `N+1.0`: the minor resets, the lenient reader fills newer minors at Service startup.
  - Runs only when the stored major is **lower** than the expected one. Same major (reinstall, repair, minor upgrade), no file, or a **newer** major (downgrade, Service fails fast) → nothing.
  - Each step is safe to retry (back up, write new, swap) and updates `SchemaVersion` as it goes.
  - First step **2 → 3: only rewrites the version to 3.0**. Later steps that transform data are expected to become `provision.ps1` actions. Keep sample files of each old shape as test fixtures for good.
  - The expected major comes from one source passed in by the build, like the app version, never typed into the `.iss`.
  - Check whether Nexus's per-user files carry a schema version needing the same treatment.
  - Hook: beside the clean-install path in `PrepareToInstall` (`Auris-Setup.iss`), with Service stopped.
- **English pack fixes without an app release** work (nexus §9), only for rewording existing keys. Publish them from the release tag, not from `main`, or unreleased rewordings ship early. Add that sentence to setup §10.1.
- **Lost-drag bug** ([pod §8](../pod/08-open-product-decisions.md)): not a release blocker; it shows only under stress tests. It is fixed when found.
- **Code signing**: SignPath Foundation (free, needs public repo + OSI licence + CI build). Firmware `.uf2` cannot be Authenticode-signed; its release stays local for now.
- **Repo**: everything goes public, old pre-releases included. Write access stays the owner's alone (GitHub permissions); README says no contributions are accepted.

## Work list

Status: `[ ]` open, `[x]` done.

**Before going public**
- [x] Licence, NOTICE, README section, Nexus Info row, firmware third-party notices.
- [x] History scan and rewrite: work email, personal email, both PCs' paths.
- [ ] **User**: GitHub Support purge (request sent 2026-10-17, awaiting reply; PR refs `refs/pull/1–3/head` still point at the old history), email privacy settings, re-clone on the work PC, delete the `E:\Auris-*.git` backups once Support confirms. Checklist artifact: https://claude.ai/artifact/QFnySGGhownHxHHbYWcUKn
- [x] Full install on a machine without the .NET Desktop Runtime: passed 2026-10-16 in a Hyper-V VM ([setup §6](../setup/06-prerequisites.md)).
- [ ] Simplify the light installer and Nexus's GitHub access once public: anonymous downloads need no sign-in ([setup §7](../setup/07-light-installer.md), [nexus §11](../nexus/11-updates.md)). Test that an installed 0.x Nexus updates to the public 1.0 release, including the cached-token path.
- [ ] Decide whether the Dev-Release variants stay published publicly.
- [ ] Public-facing files: user-oriented README (hardware and where to buy the board, install, Pod Creator, SmartScreen while unsigned), `SECURITY.md`, issue templates, and a read-through of `CLAUDE.md` and `docs/` as a stranger.
- [ ] Settings when going public: branch protection on `main`, and limiting issues and PRs if GitHub allows it.

**CI and signing** (plan agreed in outline 2026-10-15; steps 1–2 don't need a public repo)
1. [x] Split `tools/release/build-release.ps1` into `-Stage Build|Package|Release` ([setup §8](../setup/08-release-pipeline.md)); verified 2026-10-16 against the old script's output.
2. [x] Written and run 2026-10-16 ([setup §8.1](../setup/08-release-pipeline.md)): machine paths, SDK and line-ending differences fixed (setup §8.1). Reviewed 2026-10-17: actions pinned to commits, a final CI-vs-local comparison recorded in setup §8.1. `.github/workflows/release.yml`: `windows-latest`, .NET 10, Inno Setup at a pinned version, `gh` on the workflow token. Started by hand (`workflow_dispatch`); it creates a **draft** release that the user publishes, which keeps the publish go-ahead. Verify by comparing a CI build with a local build of the same commit. Stop for the user's review here.
3. [ ] Make the repo public, after the Support purge.
4. [ ] Apply to SignPath Foundation. Check their current requirements first; expected: MFA on both accounts, and a README code-signing policy naming SignPath Foundation, the approver (the owner) and what the apps send over the network (Nexus contacts GitHub for updates).
5. [ ] Wire signing: sign Auris's own `.exe`/`.dll` after Build, then the four installers after Package. The organization ID and project go in the workflow; only the API token is a secret.
   - Risk to prototype early: Inno's `unins000.exe` is only signable through `SignTool=` during compile, which would have to call SignPath's API and wait. The fallback is an unsigned uninstaller.
6. [ ] Docs: setup §8 (CI), §9 (SignPath replaces "not signed during beta"), root §9.
7. [ ] Later, optional: firmware release in CI for reproducibility (Pico SDK, xPack GCC, picotool on the runner).

**The 1.0 change itself** (one plan, then implementation)
- [x] Protocol 6 → 7, `state.json` 2.3 → 3.0 with `migrate-state.ps1`, string contract 5 → 6 (both repo packs at version 1): committed 2026-10-17, docs and changelogs with them.
- [x] Hardware, 2026-10-17: a Dev installer upgrade over installed 0.14.2 migrated `state.json` 2.3 → 3.0 (only the version line changed, `.v2.bak` identical, ACL kept); a 0.14.1 Pod showed incompatible, updated through Service and came back paired on protocol 7; that Pod on Service 0.14.2 showed incompatible and asked for the PC update.
- [ ] Publish the contract-6 packs (from the release tag) before building the 1.0 installers ([setup §10.1](../setup/10.1-language-packs.md)).
- [ ] Versions `1.0.0-beta.1` (PC) and `1.0.0` (Pod, release `pod-v1.0.0-beta.1`); the first release built by CI if it's ready.

## Rules this work must keep

- Commit as the repo owner's noreply identity (root CLAUDE.md §10.4); this PC's clone has it in repo-local config. On the work PC, pass it with `git -c` per commit and never change the global identity.
- No machine paths in any tracked file or commit message (root §7). The history is clean now; keep it that way.
- Publishing, force-pushing and making the repo public each need the user's explicit go-ahead.
