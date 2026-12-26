# First public release (1.0.0) — plan and handover

Belongs to: [root §9](../root/09-open-items.md) (going public), [setup §8–§10](../setup/08-release-pipeline.md) (CI, signing, migration), [service §3.7](../service/03-macro-architecture.md) and [§16](../service/16-pod-protocol.md) (schema and protocol bumps), [setup §10.1](../setup/10.1-language-packs.md) (packs).

State on 2026-10-15: last releases PC `v0.14.2-beta.1`, Pod `pod-v0.14.1-beta.1`; protocol 6, `state.json` schema 2.3, string contract 5. Licence done (GPL-3.0-or-later, commit `9af1fcc`, [root §6](../root/06-repository-structure.md)). History rewritten and force-pushed the same day: no work email, personal email replaced by the GitHub noreply address, no machine paths from either PC.

State on 2026-10-16: the clean-machine install test passed (`45986d7`). The work PC's clone is cleaned of the old history (branches, stash and tags moved to the rewritten commits).

State on 2026-10-17 (`main` at `83dc1f9`, pushed): the 1.0 cut-off is built and hardware-checked (protocol 7, `state.json` 3.0 through Setup's `migrate-state.ps1`, string contract 6), and CI steps 1–2 are closed. None of it is released, nor is the `connection-rejected` pipe event (`37bb3a1`); the code's versions are still 0.14.x. The main PC's installed Auris is a local test build, `0.14.3-beta.90` (Dev), with `state.json` already at 3.0, and its Pod runs a protocol-7 build of 0.14.1. The GitHub Support purge request went out 2026-10-17, no reply yet.

State on 2026-10-17, later: private pre-releases `v1.0.0-beta.1` (PC, both variants) and `pod-v1.0.0-beta.1` (firmware 1.0.0, both variants) published from `af0f1db`, after the contract-6 en/it packs (`version: 1`) went to `packages` from the same commit. Built locally, unsigned; the Build stage warned about mixed line-ending files (setup §8.1), so these binaries are not CI-comparable. The public release will be `1.0.0-beta.2`: signed, normal variants only, no GitHub sign-in.

## Next session

State on 2026-12-26, later: PC **`v1.0.1`** (unsigned, final, Latest) published from `ab758cc`, after the contract-7 en/it packs (`version: 1`) went to `packages` from the same tag. Checked: GitHub's asset digests match the built files and every asset URL answers anonymously. The update from an installed 1.0.0, through Auris Nexus, succeeded on the main PC, which is a light installation: the released `Auris-Setup-Light-1.0.1.exe` (the cached Setup is byte-identical to it) downloaded the zips and en/it packs itself, so the light installer's download is verified too (installed Service and Nexus are `1.0.1+ab758cc`, Service running, packs at contract 7). The user then reported everything working, Create Pod included. Not yet tried: the light installer's second request for the language list after a failed one (needs an elevated run with GitHub unreachable at first).

State on 2026-12-26: PC `v1.0.0` (unsigned) and Pod `pod-v1.1.0` are out. **The GitHub Support purge is done and verified**: no `refs/pull/*` on the remote, none of the 389 pre-rewrite commits resolves; PRs 1–3 remain as title and description only. **All assets of the 36 0.x releases (PC and firmware) were deleted** (user): their PC binaries embedded the checkout path, and the 0.x firmware releases shipped without third-party notices. Release pages, notes and tags stay, as do `packages`, `languages` and everything from 1.0.0 on.

In order:
1. The user's purge follow-ups: re-clone on the work PC, delete the history backup.
2. ~~Private-repo wording, then make the repo public~~ done 2026-12-26: `main` blocks force pushes and deletion (admins too), pull requests are limited to collaborators, private vulnerability reporting is on.
3. Reserve the PID at pid.codes.
4. ~~Simplify the light installer and Nexus's GitHub access for anonymous downloads~~ done 2026-12-26, released in 1.0.1 (string contract 7).
5. Apply to SignPath (CI step 4). Its conditions require that the project is "already released in the form that should be signed", so 1.0.0 stays downloadable; they also ask for a "verifiable reputation" for executables, with no stated threshold. After approval, wire signing (CI step 5); the next release after that is the first signed one, from CI. Whether to remove the unsigned assets then is decided then.

## Decided with the user (2026-10-15)

- **1.0.0 is a settling release, not a shape change**: the ecosystem as it is counts as the first release. It shipped as a private **`1.0.0-beta.1`** first (2026-10-17), then as the final, unsigned **`1.0.0`** (user, 2026-12-05: a v1 product is not released as "beta", and finals do not wait for the purge or SignPath; [setup §2](../setup/02-versioning.md)). Pod and PC both go to 1.0.
- **Cut-off from the 0.x betas by bumping, not by changing shapes**:
  - **USB `protocol_version` 6 → 7** with no wire change. A 0.x Pod then shows as incompatible and Nexus offers the update (enter-loader works at any protocol version, [service §23](../service/23-pod-firmware-update.md)); a 1.0 Pod on a 0.x PC says to update the PC. Needs a line in service §16 next to the earlier bumps ("1.0 cut-off, no shape change").
  - **`state.json` schema major 2 → 3** with no shape change, through the first real installer migration (below). Data is **kept**, not wiped.
  - **String contract 5 → 6**, all language packs republished under it at `version: 1`. The old packs stay in the `packages` release for 0.x installers.
  - The Nexus↔Service pipe is not bumped: both always ship in one installer.
- **Built 2026-10-17**: the protocol bump ([service §16](../service/16-pod-protocol.md)), the migration ([setup §5](../setup/05-install-steps.md), [service §3.7](../service/03-macro-architecture.md)) and the string contract with publishing from the release tag ([setup §10.1](../setup/10.1-language-packs.md)).
- **Lost-drag bug** ([pod §8](../pod/08-open-product-decisions.md)): not a release blocker; it shows only under stress tests. It is fixed when found.
- **Code signing**: SignPath Foundation (free, needs public repo + OSI licence + CI build). Firmware `.uf2` cannot be Authenticode-signed; its release stays local for now.
- **Repo**: everything goes public, old release pages included (without the 0.x assets, above). Write access stays the owner's alone (GitHub permissions); README says no contributions are accepted.

## Work list

Status: `[ ]` open, `[x]` done.

**Before going public**
- [x] Licence, NOTICE, README section, Nexus Info row, firmware third-party notices.
- [x] History scan and rewrite: work email, personal email, both PCs' paths.
- [ ] **User**: re-clone on the work PC and delete the `Auris-*.git` backups (the GitHub Support purge is done). Checklist artifact: https://claude.ai/artifact/QFnySGGhownHxHHbYWcUKn
- [x] Full install on a machine without the .NET Desktop Runtime: passed 2026-10-16 in a Hyper-V VM ([setup §6](../setup/06-prerequisites.md)).
- [x] Anonymous GitHub access only in the light installer and Nexus (2026-12-26; [setup §7](../setup/07-light-installer.md), [nexus §11](../nexus/11-updates.md)). Released in 1.0.1 with its contract-7 packs; the light installer's download against it worked (the main PC's 1.0.0 → 1.0.1 update). Still open: test that an installed 0.x Nexus updates to the public release. The GitHub App of the old sign-in can be deleted (user), once no 1.0.0 light installer or Nexus needs it.
- [x] Dev-Release variants: decided 2026-10-17, not published from 1.0 (installers and firmware); the source stays public and builds them with `-c Dev-Release`. To do with the release work: `tools/release` and CI build normal variants only, README "Release variants", nexus §11 variant switching, setup §8/§10, and a changelog note for 0.x Dev-Release users.
- [ ] Public-facing files: user-oriented README (hardware and where to buy the board, install, Pod Creator, SmartScreen while unsigned), `SECURITY.md`, issue templates, and a read-through of `CLAUDE.md` and `docs/` as a stranger.
- [ ] Right after going public: reserve `0x1209:0x4155` at pid.codes (a PR to their registry, which needs the public repo URL); then update `docs/service/09-debug-bridge.md` §9 and `PodIdentity.cs`'s comment, which say it is not yet reserved. PR opened 2026-12-26, waiting for their merge: https://github.com/pidcodes/pidcodes.github.com/pull/1505
- [x] Settings when going public (2026-12-26): branch protection on `main`, pull requests limited to collaborators. Issues stay on.

**CI and signing** (plan agreed in outline 2026-10-15; steps 1–2 don't need a public repo)
1. [x] Split `tools/release/build-release.ps1` into `-Stage Build|Package|Release` ([setup §8](../setup/08-release-pipeline.md)); verified 2026-10-16 against the old script's output.
2. [x] Written and run 2026-10-16 ([setup §8.1](../setup/08-release-pipeline.md)): machine paths, SDK and line-ending differences fixed (setup §8.1). Reviewed by the user 2026-10-17: actions pinned to commits; final CI-vs-local comparison (228 of 234 files identical, the rest explained) in setup §8.1.
3. [x] Make the repo public: 2026-12-26.
4. [x] Apply to SignPath Foundation: form sent 2026-12-26 (project name `Auris`), waiting for their answer. Their product-version restriction wants one value per build: the DLLs no longer carry the `+<commit>` suffix (`Directory.Build.props`), from the release after 1.0.1.
5. [ ] Wire signing: sign Auris's own `.exe`/`.dll` after Build, then the four installers after Package. The organization ID and project go in the workflow; only the API token is a secret.
   - Prototyped 2026-10-17 with a local stand-in signer (self-signed cert, 5 s sleep for the API round trip): `SignedUninstaller=yes` plus `SignTool=` makes ISCC call the signer synchronously and in order for the uninstaller template, then for `Setup.exe`; the installed `unins000.exe` carried the signature. So SignPath must sign these two files inside the compile, each submit-and-wait (one signing request per installer, four installers, so eight in all, plus the app binaries). Open: whether SignPath's free quota and approval flow allow that many; ISCC has no timeout of its own.
   - Risk to prototype early (now answered above): Inno's `unins000.exe` is only signable through `SignTool=` during compile, which would have to call SignPath's API and wait. The fallback is an unsigned uninstaller.
6. [ ] Docs: setup §8 (CI), §9 (SignPath replaces "not signed during beta"), root §9.
7. [ ] Later, optional: firmware release in CI for reproducibility (Pico SDK, xPack GCC, picotool on the runner).

**The 1.0 change itself** (one plan, then implementation)
- [x] Protocol 6 → 7, `state.json` 2.3 → 3.0 with `migrate-state.ps1`, string contract 5 → 6 (both repo packs at version 1): committed 2026-10-17, docs and changelogs with them.
- [x] Hardware, 2026-10-17: a Dev installer upgrade over installed 0.14.2 migrated `state.json` 2.3 → 3.0 (only the version line changed, `.v2.bak` identical, ACL kept); a 0.14.1 Pod showed incompatible, updated through Service and came back paired on protocol 7; that Pod on Service 0.14.2 showed incompatible and asked for the PC update.
- [x] Private `1.0.0-beta.1` released 2026-10-17 in this order (kept for the public beta.2): bump to `1.0.0-beta.1` (PC, `Directory.Build.props`) and `1.0.0` (Pod, `src/pod_version.h`, release `pod-v1.0.0-beta.1`), moving both changelogs' `[Unreleased]` under them; tag; publish the contract-6 packs from that tag ([setup §10.1](../setup/10.1-language-packs.md)); then build the installers, by CI (`draft` on) if signing is not required yet. The full installer embeds only packs already published, so the order matters.
- [x] 0.x → 1.0 upgrade with the real installers (normal, full) on the work PC's VM checkpoint: passed 2026-10-19. 0.14.2 installed clean, loaded a seeded 2.3 `state.json` (the test fixture; a VM without a Pod never writes one); `1.0.0-beta.1` over it kept settings and migrated it to 3.0, only the version line changed, `state.json.v2.bak` beside it.

## Rules this work must keep

- Commit as the repo owner's noreply identity (root CLAUDE.md §10.4); this PC's clone has it in repo-local config. On the work PC, pass it with `git -c` per commit and never change the global identity.
- No machine paths in any tracked file or commit message (root §7). The history is clean now; keep it that way.
- Publishing, force-pushing and making the repo public each need the user's explicit go-ahead.
