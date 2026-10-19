# First public release (1.0.0) — plan and handover

Belongs to: [root §9](../root/09-open-items.md) (going public), [setup §8–§10](../setup/08-release-pipeline.md) (CI, signing, migration), [service §3.7](../service/03-macro-architecture.md) and [§16](../service/16-pod-protocol.md) (schema and protocol bumps), [setup §10.1](../setup/10.1-language-packs.md) (packs).

State on 2026-10-15: last releases PC `v0.14.2-beta.1`, Pod `pod-v0.14.1-beta.1`; protocol 6, `state.json` schema 2.3, string contract 5. Licence done (GPL-3.0-or-later, commit `9af1fcc`, [root §6](../root/06-repository-structure.md)). History rewritten and force-pushed the same day: no work email, personal email replaced by the GitHub noreply address, no machine paths from either PC.

State on 2026-10-16: the clean-machine install test passed (`45986d7`). The work PC's clone is cleaned of the old history (branches, stash and tags moved to the rewritten commits).

State on 2026-10-17 (`main` at `83dc1f9`, pushed): the 1.0 cut-off is built and hardware-checked (protocol 7, `state.json` 3.0 through Setup's `migrate-state.ps1`, string contract 6), and CI steps 1–2 are closed. None of it is released, nor is the `connection-rejected` pipe event (`37bb3a1`); the code's versions are still 0.14.x. The main PC's installed Auris is a local test build, `0.14.3-beta.90` (Dev), with `state.json` already at 3.0, and its Pod runs a protocol-7 build of 0.14.1. The GitHub Support purge request went out 2026-10-17, no reply yet.

State on 2026-10-17, later: private pre-releases `v1.0.0-beta.1` (PC, both variants) and `pod-v1.0.0-beta.1` (firmware 1.0.0, both variants) published from `af0f1db`, after the contract-6 en/it packs (`version: 1`) went to `packages` from the same commit. Built locally, unsigned; the Build stage warned about mixed line-ending files (setup §8.1), so these binaries are not CI-comparable. The public release will be `1.0.0-beta.2`: signed, normal variants only, no GitHub sign-in.

## Next session

State at the end of 2026-10-17 (`main` pushed): everything that needs no public repo is done: public-facing files (README with the code-signing policy and an AI-assistance note, `SECURITY.md`, issue templates), the docs read-through (fixes committed; 17 judgement calls left for the user in [docs-readthrough.md](docs-readthrough.md)), the `unins000.exe` signing prototype and setup §9, normal-only releases from 1.0 (`4bf899d`). The user's GitHub account has 2FA and its email privacy settings are done. SignPath needs the repo public before applying; the SignPath account (with MFA) is set up after approval.

Waiting for: the GitHub Support purge reply. Then, in order:
1. ~~The 0.x → 1.0 upgrade test with the real installers on the work PC's VM~~: passed 2026-10-19.
2. ~~The 17 read-through judgement calls~~: settled 2026-10-19; #7 and section C remain for the public switch.
3. After Support confirms: the user's purge follow-ups (re-clone on the work PC, delete the backups), then make the repo public (work list, CI step 3) and the "Settings when going public".
4. Simplify the light installer and Nexus's GitHub access for anonymous downloads.
5. Apply to SignPath (CI step 4); after approval, wire signing (CI step 5) and release the public, signed `1.0.0-beta.2` from CI.
6. Before the final `1.0.0`: release tags without `-beta.N` (work list).
The Hyper-V VM `Auris-CleanInstall` on the work PC has a checkpoint "Clean Windows 11 (no Auris, no .NET)" for the 0.x → 1.0 upgrade test with the real installers (install 0.14.2, then 1.0). Sign in at the console, not through Enhanced Session.

## Decided with the user (2026-10-15)

- **1.0.0 is a settling release, not a shape change**: the ecosystem as it is counts as the first release. It shipped as a private **`1.0.0-beta.1`** first (2026-10-17); the public, signed `1.0.0-beta.2` follows, then `1.0.0`. Pod and PC both go to 1.0.
- **Cut-off from the 0.x betas by bumping, not by changing shapes**:
  - **USB `protocol_version` 6 → 7** with no wire change. A 0.x Pod then shows as incompatible and Nexus offers the update (enter-loader works at any protocol version, [service §23](../service/23-pod-firmware-update.md)); a 1.0 Pod on a 0.x PC says to update the PC. Needs a line in service §16 next to the earlier bumps ("1.0 cut-off, no shape change").
  - **`state.json` schema major 2 → 3** with no shape change, through the first real installer migration (below). Data is **kept**, not wiped.
  - **String contract 5 → 6**, all language packs republished under it at `version: 1`. The old packs stay in the `packages` release for 0.x installers.
  - The Nexus↔Service pipe is not bumped: both always ship in one installer.
- **Built 2026-10-17**: the protocol bump ([service §16](../service/16-pod-protocol.md)), the migration ([setup §5](../setup/05-install-steps.md), [service §3.7](../service/03-macro-architecture.md)) and the string contract with publishing from the release tag ([setup §10.1](../setup/10.1-language-packs.md)).
- **Lost-drag bug** ([pod §8](../pod/08-open-product-decisions.md)): not a release blocker; it shows only under stress tests. It is fixed when found.
- **Code signing**: SignPath Foundation (free, needs public repo + OSI licence + CI build). Firmware `.uf2` cannot be Authenticode-signed; its release stays local for now.
- **Repo**: everything goes public, old pre-releases included. Write access stays the owner's alone (GitHub permissions); README says no contributions are accepted.

## Work list

Status: `[ ]` open, `[x]` done.

**Before going public**
- [x] Licence, NOTICE, README section, Nexus Info row, firmware third-party notices.
- [x] History scan and rewrite: work email, personal email, both PCs' paths.
- [ ] **User**: GitHub Support purge (request sent 2026-10-17, awaiting reply; PR refs `refs/pull/1–3/head` still point at the old history), re-clone on the work PC, delete the `E:\Auris-*.git` backups once Support confirms. Checklist artifact: https://claude.ai/artifact/QFnySGGhownHxHHbYWcUKn
- [x] Full install on a machine without the .NET Desktop Runtime: passed 2026-10-16 in a Hyper-V VM ([setup §6](../setup/06-prerequisites.md)).
- [ ] Simplify the light installer and Nexus's GitHub access once public: anonymous downloads need no sign-in ([setup §7](../setup/07-light-installer.md), [nexus §11](../nexus/11-updates.md)). Test that an installed 0.x Nexus updates to the public 1.0 release, including the cached-token path.
- [x] Dev-Release variants: decided 2026-10-17, not published from 1.0 (installers and firmware); the source stays public and builds them with `-c Dev-Release`. To do with the release work: `tools/release` and CI build normal variants only, README "Release variants", nexus §11 variant switching, setup §8/§10, and a changelog note for 0.x Dev-Release users.
- [ ] Public-facing files: user-oriented README (hardware and where to buy the board, install, Pod Creator, SmartScreen while unsigned), `SECURITY.md`, issue templates, and a read-through of `CLAUDE.md` and `docs/` as a stranger.
- [ ] Right after going public: reserve `0x1209:0x4155` at pid.codes (a PR to their registry, which needs the public repo URL); then update `docs/service/09-debug-bridge.md` §9 and `PodIdentity.cs`'s comment, which say it is not yet reserved.
- [ ] Settings when going public: branch protection on `main`, and limiting issues and PRs if GitHub allows it.

**CI and signing** (plan agreed in outline 2026-10-15; steps 1–2 don't need a public repo)
1. [x] Split `tools/release/build-release.ps1` into `-Stage Build|Package|Release` ([setup §8](../setup/08-release-pipeline.md)); verified 2026-10-16 against the old script's output.
2. [x] Written and run 2026-10-16 ([setup §8.1](../setup/08-release-pipeline.md)): machine paths, SDK and line-ending differences fixed (setup §8.1). Reviewed by the user 2026-10-17: actions pinned to commits; final CI-vs-local comparison (228 of 234 files identical, the rest explained) in setup §8.1.
3. [ ] Make the repo public, after the Support purge.
4. [ ] Apply to SignPath Foundation. Check their current requirements first; expected: MFA on both accounts, and a README code-signing policy naming SignPath Foundation, the approver (the owner) and what the apps send over the network (Nexus contacts GitHub for updates).
5. [ ] Wire signing: sign Auris's own `.exe`/`.dll` after Build, then the four installers after Package. The organization ID and project go in the workflow; only the API token is a secret.
   - Prototyped 2026-10-17 with a local stand-in signer (self-signed cert, 5 s sleep for the API round trip): `SignedUninstaller=yes` plus `SignTool=` makes ISCC call the signer synchronously and in order for the uninstaller template, then for `Setup.exe`; the installed `unins000.exe` carried the signature. So SignPath must sign these two files inside the compile, each submit-and-wait (one signing request per installer, four installers, so eight in all, plus the app binaries). Open: whether SignPath's free quota and approval flow allow that many; ISCC has no timeout of its own.
   - Risk to prototype early (now answered above): Inno's `unins000.exe` is only signable through `SignTool=` during compile, which would have to call SignPath's API and wait. The fallback is an unsigned uninstaller.
6. [ ] Docs: setup §8 (CI), §9 (SignPath replaces "not signed during beta"), root §9.
7. [ ] Later, optional: firmware release in CI for reproducibility (Pico SDK, xPack GCC, picotool on the runner).

**The 1.0 change itself** (one plan, then implementation)
- [x] Protocol 6 → 7, `state.json` 2.3 → 3.0 with `migrate-state.ps1`, string contract 5 → 6 (both repo packs at version 1): committed 2026-10-17, docs and changelogs with them.
- [x] Hardware, 2026-10-17: a Dev installer upgrade over installed 0.14.2 migrated `state.json` 2.3 → 3.0 (only the version line changed, `.v2.bak` identical, ACL kept); a 0.14.1 Pod showed incompatible, updated through Service and came back paired on protocol 7; that Pod on Service 0.14.2 showed incompatible and asked for the PC update.
- [x] Private `1.0.0-beta.1` released 2026-10-17 in this order (kept for the public beta.2): bump to `1.0.0-beta.1` (PC, `Directory.Build.props`) and `1.0.0` (Pod, `src/pod_version.h`, release `pod-v1.0.0-beta.1`), moving both changelogs' `[Unreleased]` under them; tag; publish the contract-6 packs from that tag ([setup §10.1](../setup/10.1-language-packs.md)); then build the installers, by CI (`draft` on) if signing is not required yet. The full installer embeds only packs already published, so the order matters.
- [ ] **Before the final `1.0.0` (after the public beta.2): release tags without `-beta.N`.** Found 2026-10-17. `build-release.ps1` refuses a version not of the form `X.Y.Z-beta.N`; `build-pod-release.ps1` requires `-Beta` and always tags `pod-v<ver>-beta.<N>`; Nexus's `PodRelease` tag pattern needs `-beta.<N>`, so a `pod-v1.0.0` release would be invisible to installed Nexus. `AppRelease` already reads `v1.0.0`. The Nexus side must ship in a beta *before* the final release, so installed Nexus can see it; decide with the user the final tag names (`v1.0.0`, `pod-v1.0.0`) and whether final releases drop the pre-release flag.
- [x] 0.x → 1.0 upgrade with the real installers (normal, full) on the work PC's VM checkpoint: passed 2026-10-19. 0.14.2 installed clean, loaded a seeded 2.3 `state.json` (the test fixture; a VM without a Pod never writes one); `1.0.0-beta.1` over it kept settings and migrated it to 3.0, only the version line changed, `state.json.v2.bak` beside it.

## Rules this work must keep

- Commit as the repo owner's noreply identity (root CLAUDE.md §10.4); this PC's clone has it in repo-local config. On the work PC, pass it with `git -c` per commit and never change the global identity.
- No machine paths in any tracked file or commit message (root §7). The history is clean now; keep it that way.
- Publishing, force-pushing and making the repo public each need the user's explicit go-ahead.
