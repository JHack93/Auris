# Auris — Ecosystem Index

**§2 Overview.** Auris lets the user mute/unmute and set the volume of any audio device — especially **microphones**, which lack media keys — from a custom round touch device, the **Auris Pod** (Waveshare RP2350 Touch AMOLED 1.43"), paired with a Windows PC. Behaviour is identical for input and output devices. The Pod must enumerate as a **USB vendor-class plug-and-play device with no manual driver install**.

This file is the index and the rulebook: rules that apply to every task are written here in full; everything else lives in chapter files, listed below with when to read them. Every component has its own `CLAUDE.md` index built the same way. Section numbers (`§N`, `§N.M`) are stable citation IDs across all documents; §1 (purpose and scope) is this paragraph.

## 3. Components

| Component | What it is | Index | Status |
|---|---|---|---|
| **Auris Service** | Windows Service, C#/.NET 10 — the brain; the only owner of real state | [`src/Auris.Service/CLAUDE.md`](src/Auris.Service/CLAUDE.md) | Built; verified against a real Pod, installed as `NT SERVICE\AurisService` |
| **Auris Pod** | RP2350 firmware, C, Pico SDK + TinyUSB + LVGL 8 — on-device mute toggle and volume arc | [`src/Auris.Pod/CLAUDE.md`](src/Auris.Pod/CLAUDE.md) | Built and hardware-confirmed (USB, multicore, display, touch, settings panel, storage, A/B firmware update, developer tools) |
| **Auris Nexus** | Companion app, C#/.NET 10, Blazor Hybrid on WPF — configuration/monitoring GUI | [`src/Auris.Nexus/CLAUDE.md`](src/Auris.Nexus/CLAUDE.md) | Built; every screen running against a live Service; app/package/firmware updates built |
| **Auris.Contracts** | Shared C# library — pipe DTOs, protocol types (generated), firmware-image parser | — (covered by [root §5](docs/root/05-interoperability.md) and [service §15.1](docs/service/15-implementation.md)) | Built |
| **Auris Setup** | Inno Setup installer + release pipeline for the PC software | [`src/Auris.Setup/CLAUDE.md`](src/Auris.Setup/CLAUDE.md) | Built; full and light installers and the `state.json` major migration verified |

Versions: PC software (Service, Nexus, Setup share one version) and Pod firmware version independently; after a series of `0.x` betas, the 1.0 line began with PC software 1.0.0-beta.1 and Pod firmware 1.0.0; from PC 1.0.0 and firmware 1.0.0 releases are final, and a beta is optional ([setup §2](docs/setup/02-versioning.md)). Releases from 0.9.0-beta.1 (PC) and 0.7.0 (Pod) up to 1.0.0-beta.1 carried a normal and a Dev-Release variant; later ones carry the normal variant only, and a Dev-Release is built from source.

## Ecosystem chapters (§5, §6, §9, §11)

| § | File | Read when | Skip when |
|---|---|---|---|
| 5 | [Interoperability](docs/root/05-interoperability.md) | Anything crossing a component boundary: component roles, the Nexus↔Service pipe contract (settings shape, mirrored and restart-required settings, scopes), the Pod↔Service USB shape and channels, protocol code generation, bootstrap, versioning, the firmware-update contract | Work wholly inside one component |
| 6 | [Repository structure](docs/root/06-repository-structure.md) | Finding where something lives; other repos, kept branches, external reference material | You already know the path |
| 9 | [Open items](docs/root/09-open-items.md) | Planning cross-cutting work; checking whether a topic is settled | Component-only work (use its own open-items chapter) |
| 11 | [Test tools](docs/root/11-test-tools.md) | Building or changing a developer tool that drives a component (Virtual Pod, the Pod test bench): the principles every such tool follows | Using an existing tool (its own chapter and README) |

## 4. Architectural Principles (always apply)

Non-negotiable defaults for every component; a component document may add detail, never contradict them.

**4.1 Event-driven everywhere — no polling.** No component polls for state. Service observes audio via Core Audio notifications and USB via `CM_Register_Notification` and overlapped I/O; Nexus receives pushed events. Sanctioned exceptions, and only these: one enumeration pass at Service startup ([§5.5](docs/root/05-interoperability.md)); one loader enumeration pass when the user starts Pod detection ([§5.8](docs/root/05-interoperability.md)); Nexus's 20 Hz pointer check while its nav rail is expanded (UI hover only, [nexus §8.5](docs/nexus/08-theming.md)); the GitHub device-flow wait during a sign-in, bounded by the code's expiry ([nexus §11](docs/nexus/11-updates.md)); on the Pod, LVGL's render clock and the IRQ-gated touch read ([pod §5.1](docs/pod/05-touch-interaction.md)).

**4.2 Single source of truth.** Auris Service alone mutates or authoritatively reads real-world state (audio devices, Pod connections, associations). Pod and Nexus are views/controllers: they display state and request changes, never read hardware/OS state directly, never keep their own copy of truth.

**4.3 Single command surface.** Service exposes exactly one named pipe carrying every command; there is no separate CLI — manual use is a raw connection to the same pipe. Dangerous and developer-only commands are separated **by release variant, not by elevation**: a **Dev-Release** of Service and Nexus carries them, a normal release does not contain them at all, and **Service performs no privilege check on any command** (it touches no critical OS area). Nexus has no logic of its own; it is a client of this surface. Detail: [service §18](docs/service/18-release-variants.md).

**4.4 No background database.** Persistence is file-based JSON under `%ProgramData%\Auris` (a service account has no usable `%AppData%`).

**4.5 Multi-Pod by design.** N Pods at once (unique USB serial each, one Pod↔audio-device association per Pod), even though real use is one Pod.

**4.6 Official naming.** In prose: **Auris Pod**, **Auris Service**, **Auris Nexus**, **Auris Setup**. Dotted names (`Auris.Pod`, …) only for code and folders. Named features keep their name in every language: **Auris Pod Creator** is Auris Nexus's flow that turns a board into an Auris Pod ([§5.8](docs/root/05-interoperability.md)); the button that opens it keeps the short verb, "Create Pod".

## 7. Development Environment (always apply)

- **No machine-specific paths in the repo** — not in scripts, build files, docs or generated headers. Tools are found the standard way (`PATH`, documented environment variables, `vswhere`, an installer's own registry record); where each developer installs things is their own business, kept in a gitignored `CLAUDE.local.md` on that machine. `tests/Auris.Repo.Tests` fails on a tracked file naming a machine's paths. Resolve real paths on the machine at hand rather than assuming them.
- **Every machine has a `CLAUDE.local.md` at the repo root** (gitignored, never committed): the paths and rules that hold only on that machine — where each toolchain, SDK and tool is installed, drives and their roles, the local dev Service/Nexus setup, and any machine-only quirk. Never transient state such as which devices are plugged in: when a task needs the attached Pods or loaders, enumerate them live (`Get-PnpDevice -PresentOnly`, `VID_1209&PID_4155` running, `VID_2E8A&PID_000F` in its loader). At the start of a session, read it if it exists; if it does not, create it before any build, flash or install work by resolving each tool on the machine (`PATH`, `vswhere`, registry, environment variables), and confirm with the user what cannot be resolved. Keep it current: when a path is found to be wrong or a new machine-only fact comes up, update it in the same session. Repo files never cite its content.
- **Never put a double quote inside an argument to a native program from Windows PowerShell 5.1**: it strips or splits them. A multi-line commit message inline (`git commit -m @'…'@`) is split into pathspecs, so write it to a file and use `git commit -F <file>`, even for a one-off; take `gh` output as `--json … | ConvertFrom-Json`, never a quoted `--jq`; anything longer or quote-heavy goes in a script file run with `-File`.
- **PowerShell scripts (`.ps1`) are the one exception: UTF-8 *with* a BOM** (`.editorconfig` sets it for editors, `tests/Auris.Repo.Tests` fails without it). Windows PowerShell 5.1 reads a BOM-less script as ANSI, so `§` and `—` arrive mangled, and a `—` inside a string literal decodes to a curly quote that PowerShell parses as a real quote.
- **Write any other file a tool will read as UTF-8 without a BOM**: Windows PowerShell 5.1's `Set-Content -Encoding utf8`, `Out-File` and `>` add one (it then shows up in commit subjects). Use the Write tool or `[IO.File]::WriteAllText($path, $text, [Text.UTF8Encoding]::new($false))`; after committing, check `git log -1 --format=%s` starts with the type. `Get-Content` without `-Encoding UTF8` also mangles non-ASCII.
- **An elevated process must not assume it sees the user's profile**: under Windows 11 Administrator Protection it sees an isolated copy of `%LocalAppData%`. Do per-user work as the user ([setup §5](docs/setup/05-install-steps.md)).
- **No PowerShell `Add-Type` screen capture or runtime-compiled P/Invoke** — the antivirus blocks it. For UI checks use CDP (`Page.captureScreenshot`) and look before claiming a visual result.
- **Stop a dev Service or Nexus gracefully** (Ctrl+C), not with a kill; say so when only a kill is possible.
- Component toolchain detail (SDK versions, build scripts) belongs in the component's chapters.

## 8. Documentation Conventions (always apply)

- **Structure.** This file and each component's `CLAUDE.md` are indexes: general information, the rules that always apply, and one row per chapter saying when to read it and when to skip it. Chapters live in `docs/root/` and `docs/<component>/` (`service`, `pod`, `nexus`, `setup`), **one file per numbered section**, named `NN-slug.md`, whose first heading is `# N. Title` (subsections `## N.M`). A new chapter gets a new number and a row in its index; a published number is never reused or renumbered — a section that goes away is folded into the index or marked retired, and the index says which. One exception to the file naming: Setup's §10.1 (language packs) has its own file, `docs/setup/10.1-language-packs.md`, because it outgrew its parent and is cited from scripts by that path.
- **Read only what the task needs.** Go from an index to the one chapter its table points at. In a large chapter (over ~20 KB, e.g. pod §2, pod §4, service §3), grep for the `## N.M` heading you need and read just that range by offset rather than the whole file; widen only if the subsection points elsewhere.
- **Citations** name the file and the section, in prose as `docs/service/16-pod-protocol.md §16.2` or `src/Auris.Service/CLAUDE.md` for an index; inside docs as a relative link (`[service §16.2](../service/16-pod-protocol.md)`). **Code comments cite the chapter file** the same way. Always say *why* the reader should follow a reference; never restate the referenced content.
- **Ownership.** Root chapters state cross-cutting contracts only; a component chapter states its own implementation and cites the root for contracts. Sibling components may cite each other directly when a contract is bilateral (the USB protocol).
- **"The user" in a decision note** ("(user, 2026-10-15)") means the maintainer who made the decision, not an end user of Auris.
- **Keep chapters current, not historical.** Write the decision and its reason as it stands; keep dates, measured numbers, what failed and why (one line per rejected design or correction), and drop narration of how a session went. A user correction changes the text — never leave a hedge note doubting the code.
- **Open items live only in each document's open-items chapter**; a closed item is deleted there once its outcome is written into its chapter.
- **`docs/clipboard/`** holds temporary notes for **open** work only (`/clipboard` command). When a topic closes, its findings move into the owning chapter and the file is deleted; git history keeps the old text.

## 10. Coding Conventions (always apply)

A component document may add rules of its own (e.g. Nexus's component and CSS rules, [nexus §8.10](docs/nexus/08-theming.md)), never contradict these. They apply to new code; existing code that predates them is brought in line when it is touched or in a dedicated pass.

**10.1 Code**
- **Code and code comments are always in English**, whatever language the conversation is in.
- **Microsoft/.NET conventions** are the default reference, also for C and Python where no stronger local convention exists; match a component's established style.
- **Nullable reference types stay on and are respected**; `!` only with a genuine reason in a comment beside it.
- **Async all the way for I/O**: no `.Result`, `.Wait()`, `.GetAwaiter().GetResult()`. The one sanctioned shape is a synchronous entry point that must stay synchronous for a documented reason, blocking once on its async body (Nexus's `Main` — never make it `async`).
- **Abstraction vs. optimisation depends on the component**: the PC side favours clean, idiomatic, highly abstracted code; Auris Pod puts performance and footprint first and earns its abstractions.

**10.2 Design**
- **Established industry practice by default**; deviate only for a clear, stated reason.
- **Clarity over cleverness. KISS, YAGNI, DRY.** No configurability nothing needs yet — except that **protocol and architectural magic values are Dev-Release tunables** (Developer category, never user settings).
- **Fix root causes, not symptoms.** A failing build or test is reported with its real error and fixed at the cause, never suppressed.
- **No new library, pattern or architectural approach enters a component without being flagged first.** Protocol and wire-format decisions are proposed with pros and cons, never decided alone.

**10.3 Working method**
- **Plan before non-trivial work** (multi-file, architecturally ambiguous, or behaviour not fully specified): what changes, which files, what is risky; wait for a go-ahead. Small, clearly scoped fixes are just done. A go-ahead on a plan that lists a commit authorises that commit.
- **Stop and ask** when an ambiguity would meaningfully change the implementation; not for what the code or context answers.
- **Always say how the work was verified** — what was built, which tests ran, what was reproduced by hand. Verify on real data and run scripts the way their caller does before shipping. Give the user run-ready commands; drive hardware tests yourself and ask only for physical actions.
- **Test rigour follows what the code is**: protocol and state handling warrant more than a label; when the right level is not obvious, ask.

**10.4 Git**
- **Never commit or push without an explicit instruction** for that change. Stage and prepare, then wait.
- **Commit as the GitHub account `gh` is signed in as, never as the machine's default git identity**: a machine may carry another account's global identity, which must not reach this repo's history. Before the first commit in a session, compare `git config user.name`/`user.email` with the owner's identity on this repo's own commits (`git log -1 --format='%an <%ae>' --author=jhack93`; the account's email is private, so `gh` cannot show it); if they differ, commit with `git -c user.name=… -c user.email=…` and never change the machine's global identity.
- **Conventional Commits** with a component scope (`fix(nexus):`, `feat(pod):`, `docs:`): short imperative summary, body when useful, message via file (see above).
- **A user-visible change carries its changelog entry in the same commit**: `## [Unreleased]` in `CHANGELOG.md` (Service, Nexus, Setup) or `src/Auris.Pod/CHANGELOG.md` (firmware), written for users. Docs-, test- and refactor-only commits need none. The release notes are built from these sections, so an entry left for later is missing from the release.
- **Publishing a release is outward-facing**: only on the user's explicit go-ahead.
- **Branching**: `main` plus short feature branches when useful; direct commits to `main` are fine; pull requests not required.

Development order was Service → Pod → Nexus, then Setup.
