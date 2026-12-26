# Docs read-through before going public (2026-10-17)

A stranger's read of root `CLAUDE.md`, `README.md`, `SECURITY.md`, each component's `CLAUDE.md` and `README.md`, and every chapter in `docs/root`, `docs/service`, `docs/pod`, `docs/nexus`, `docs/setup` (not `docs/clipboard`). Line numbers are from before the fixes.

How it was checked:
- **Relative links and anchors**, mechanically, in every tracked `.md` outside `docs/clipboard`, LVGL and the notices: none broken (the one hit, root `CLAUDE.md:60`, is the citation example inside backticks).
- **`§N.M` link text against the target file's headings**: none wrong.
- **Chapter paths cited anywhere in the repo** (code comments included): all exist.
- **Commit hashes cited in docs**: five no longer resolve after the history rewrite (A1).

Status: **[fixed]** = applied in the working tree (not committed); **[judgement]** = left for you; **[public switch]** = wording that only made sense while the repo was private, left as is on purpose.

## A. Clear-cut, fixed in the working tree

### A1. Commit hashes lost in the history rewrite [fixed]
Each mapped to its rewritten commit by content (same tree contents or the commit that deleted the file):
- `docs/root/05-interoperability.md:68`, `docs/pod/10-firmware-update.md:3`, `docs/service/23-pod-firmware-update.md:3`: `c6859d5` → `adebcdf` (tip of `spike/pod-firmware-update`; holds `tools/debug/fw-update-bootsel`, `fw-update-tbyb` and `docs/clipboard/nexus-firmware-update.md`).
- `docs/pod/02-usb-transport.md:312`, `docs/pod/09-runtime-tunables.md:147`: `cd96cc5` → `4c30aeb` (the commit that deleted `core1/interaction_sim.c`).
- `docs/service/15-implementation.md:44`: `git show 7e623a4:docs/clipboard/audio-live-hardware-tests.md` → `bae1bad:` (last commit holding the file).
- `docs/service/21-pipe-surface-audit.md:7`: `git show e5b02cd:docs/clipboard/discovery-source-health.md` → `67c885f:` (same).

### A2. Wrong or stale citations [fixed]
- `docs/pod/02-usb-transport.md:172`: "[§6.5](06-execution-budget.md)'s unused combination" points at pod §6.5 (FPU); meant service §6.5 → `[service §6.5](../service/06-entity-lifecycle.md)`.
- `docs/service/15-implementation.md:89`: `reconnect-pod` row cites `[§14]` (2026-09-30), but §14 has nothing open → citation dropped.
- `docs/service/22-first-real-pod-run.md:33`: "the multi-Pod shutdown hints, still in [§14]" — measured 2026-10-12 ([§8]) and §14 is empty → now cites §8.
- `src/Auris.Service/README.md:73`: "remaining items (the installer-owned `state.json` migration, measuring the shutdown hints, …)" — both done; §14 and §15.6 are empty → reworded.
- `src/Auris.Nexus/CLAUDE.md:32`: §12 row "Need the mockup canvas link" — the link was removed → "what the GUI was built from".
- `docs/nexus/07-release-variants.md:30`: "see the mockup ([§12])" → the running app is the reference.

### A3. Plain staleness [fixed]
- `CLAUDE.md:5`: "all are `0.x` betas, each published as a normal and a Dev-Release variant (PC software from 0.9.0-beta.1, Pod firmware from 0.7.0)" — PC is 1.0.0-beta.1, Pod 1.0.0, and releases after 1.0.0-beta.1 carry the normal variant only.
- `docs/pod/02-usb-transport.md:98`: Data channel "not yet in a released firmware" — shipped since 0.12.0.
- `docs/pod/03-multicore.md:35`: "Ring overflow/backpressure policy is still open (§3.5)" — decided 2026-10-15 in §3.5.
- `docs/pod/04-display-rendering.md:97`: "Captions are English placeholders … `language_id` has nothing to select between yet" — Italian exists, the Language page selects it.
- `docs/pod/04-display-rendering.md:111`: alias "belongs to the future settings panel" — it is the panel's bottom status (§4.11).
- `docs/pod/04-display-rendering.md:149`: "both installed on `D:\` per [root §7]" — a machine path, and root §7 says the opposite → points at `tools/icon-gen/README.md`.
- `docs/pod/05-touch-interaction.md:44`: "the hook the swipe-down attaches to when it exists" — it exists (§4.11).
- `docs/pod/09-runtime-tunables.md:66`: flash map "(~29 KB today, …)" — the image is ~390 KB; dropped the figure.
- `src/Auris.Pod/README.md:24`: "Not built yet: themes and long-press" — long-press was closed as unassigned (pod §8); plus two typos ("the settings panel the A/B", "a developer tools").
- `docs/service/03-macro-architecture.md:152`: "Constants: maximum pipe line length, control-frame size, mailbox capacities" — the line limit and the capacities became Developer settings (same section, above) → wire-format constants and static array sizes.
- `docs/service/20-trace-stream.md:59`: `trace --serial <S> --level <0|1|2>` — the pipe takes `off|semantic|frames` (`CommandRouter.cs:180`, §15.4).
- `docs/service/15-implementation.md:115`: missing full stop ("…first No `--level`…").
- `docs/setup/08-release-pipeline.md:23`: "Inputs: Its actions are pinned…" — sentence order garbled; "this PC" (lines 30–32) → the development PC.

### A4. Internal shorthand a newcomer cannot decode [fixed]
- `docs/service/03-macro-architecture.md:39` ("anche se celibe"), `:47` ("a coppia perfettamente funzionante"), `docs/service/06-entity-lifecycle.md:16, 18, 38` ("celibe", "a regime"): Italian glosses of English text already there → removed.
- `docs/service/03-macro-architecture.md:123, 140`: "backlog D3", "backlog D4" — defined nowhere → removed.
- `docs/service/05-command-surface.md:5`: example name `"Mic Ufficio"` → `"Desk Mic"`.

## B. Judgement calls — settled 2026-10-19

All applied except #3 (pid.codes, now on the go-public work list) and #7 (with the public switch). #8: `docs/clipboard/README.md` stays, so nothing changed.

1. **Private reference repo `JHack93/rp2350-winusb-composite`** is cited as *the* working reference implementation throughout pod §2 (`docs/pod/02-usb-transport.md:3, 5, 11, 25, 75, 111, 127`) and in `docs/root/06-repository-structure.md:30`, including tools a reader is told to use (`tools/show-usb-state.ps1`, `PipeProbe`, `clean-usb-cache.ps1`). A stranger cannot open it. Options: publish it (it also holds Waveshare's material, whose licence would need checking), or reword to "a private companion repo, not published" and keep the arithmetic in pod §2 (already there).
2. **`auris-rp2350-reference` skill** (`src/Auris.Pod/CLAUDE.md:3`, `docs/root/06-repository-structure.md:30`): agent tooling only the maintainer has. Fine for an agent index; a stranger sees a dead name. Perhaps "Waveshare's wiki page for the board" first, the skill second.
3. **PID reservation at pid.codes** (`docs/service/09-debug-bridge.md:8`, `src/Auris.Contracts/Protocol/PodIdentity.cs:17-20`): `0x1209:0x4155` is "not yet formally reserved — pid.codes requires that only before public distribution". Going public is that point: a pid.codes PR is due, and the doc sentence changes when it lands.
4. **Open items living outside open-items chapters** (root §8 rule): `docs/pod/02-usb-transport.md` §2.6 (both bullets; the second duplicates pod §8), §2.7 line 166 ("the long-idle check … is still to run"), §2.10 line 337 ("a long series and a device disable/enable are still to run"); `docs/pod/03-multicore.md:82` (SWD/RTT not built); `docs/pod/04-display-rendering.md` §4.8 "Open items" (band height, `LV_MEM_SIZE`). Move to pod §8 or mark as accepted.
5. **`docs/service/15-implementation.md` §15.3** says each provisional choice "maps to an open item in §14" and is "not agreed — to be discussed", but §14 says nothing is open. Either accept the five choices (move each into its section) or list them in §14.
6. **`state.json` major migration / the 0.x → 1.0 upgrade test**: `CLAUDE.md:15` ("major-migration flow open") and `src/Auris.Setup/README.md:49` ("Still open: the `state.json` migration flow on upgrade") call it open, but `docs/setup/10-open-items.md` does not list it, and the only record of the pending real-installer upgrade test is `docs/clipboard/public-release-1.0.md`, which is deleted before going public. Add it to setup §10 (or close it there once the VM test passes).
7. **`docs/root/09-open-items.md:7`** links `docs/clipboard/public-release-1.0.md`; the link breaks when `docs/clipboard` is deleted. The item itself closes with the public switch.
8. **`docs/clipboard` deletion vs. the references to the folder**: `README.md:58` (structure tree), `docs/root/06-repository-structure.md:13`, root `CLAUDE.md` §8, `.claude/commands/clipboard.md`. If the folder goes entirely, keep a `docs/clipboard/README.md` (or reword those lines) so the convention still has a home.
9. **`docs/pod/09-runtime-tunables.md:12`**: "The durable answer is for the Pod to advertise its own catalogue … Undecided, and listed in §8" contradicts line 10 and pod §8, both saying it was decided 2026-10-13 (a catalogue in the protocol contract, not advertised by the Pod). Whether a language/theme catalogue in the contract bumps `protocol_version` (the drift line 12 worries about) is for you to state.
10. **`docs/pod/09-runtime-tunables.md:131`**: "The same applies to any future firmware-update flow, which root §5.3's pause protocol should state" — firmware updates go through the boot ROM loader now, not the Bulk pause protocol; the sentence can go.
11. **`docs/pod/04-display-rendering.md:50`**: "Widget consequence of the spinner's size … cosmetically harmless in an error state" — written for the `Unanswered` spinner, which became an icon on 2026-10-13; the spinner now shows only for Connecting…/Configuring….
12. **`docs/service/03-macro-architecture.md:163`**: values that must agree lists "Pipe name and `MaxLineBytes`: Nexus and Service", but line 125 says only Service enforces a line limit and it is not mirrored.
13. **`docs/service/15-implementation.md:83`**: `list-pods` status values omit `waiting-for-loader`, `updating`, `in-loader` (service §6.2, §23.6).
14. **`docs/service/23-pod-firmware-update.md:80`**: "Once every Pod is saved at its first handshake (§6.1), that second case goes away" — that was built 2026-10-08; only a forgotten-then-pruned Pod is left. Reword to the present.
15. **"the user" in decision notes** ("(user, 2026-10-15)", "the user's PC") means the maintainer. A stranger will read it as an end user. One line in root `CLAUDE.md` §8 would settle it; "the user's PC" in `docs/setup/05-install-steps.md:20` and `docs/setup/11-implementation.md:3, 50` could become "the maintainer's PC".
16. **Personal identifiers**: the Pod's chip serial `716F4DA814D79F65` (`docs/service/22-first-real-pod-run.md:3`, `docs/pod/02-usb-transport.md:71`) — harmless, but a placeholder would do; Nexus Info's "© 2026 Giuseppe Gasparro and contributors" (`docs/nexus/05-screens.md:58`) — the name is intended, "and contributors" sits oddly with "takes no contributions".
17. **Minor shorthand**: "Darkly-like" (`docs/nexus/08-theming.md:15`, Bootswatch's theme) could name its source.

## C. Only meaningful while the repo is private [public switch]

Fixed in the working tree on 2026-12-26, ahead of the switch. README.md:12 stays (releases are still unsigned). Left to the light-installer simplification, since they are in code: the access page's "private GitHub repository" line in `Auris-Setup.iss` and the comments in `GitHubSource.cs`, `PodRelease.cs` and `github-download.ps1`. The list as found:
- `README.md:12` and `src/Auris.Setup/README.md:45`: unsigned builds / "Until releases are code-signed" (signing starts with the public release, setup §9).
- `docs/root/05-interoperability.md:75`: "browser sign-in or pasted token while the repository is private".
- `docs/root/06-repository-structure.md:30`: "(private until v1.0.0)".
- `docs/nexus/05-screens.md:52` ("Auris goes open source at v1.0.0"), `:56` (links "work only for someone with access while the repo is private").
- `docs/nexus/11-updates.md:15` (sign-in path), `:48` ("asks for GitHub access twice while the repository is private").
- `docs/setup/07-light-installer.md` title ("Possibly-Private Repo"), lines 3, 5, 12, 18.
- `src/Auris.Setup/CLAUDE.md:25` ("Downloading from the private repo"), `src/Auris.Setup/README.md:21` ("Access to a private repo goes through…").
- `docs/root/09-open-items.md:7`: the 1.0 item itself.

## D. Checked and fine
- No local paths, machine names ("work PC", "main PC"), emails or private claude.ai links in the scope above (the only hits are in `docs/clipboard/`, out of scope, and `CLAUDE.local.md`, untracked).
- `SECURITY.md`, `docs/root/11-test-tools.md`, `docs/nexus/02-stack.md`–`04`, `06`, `09`, `10`, `docs/setup/02`–`04`, `06`, `09`, `10.1`: nothing found.
