# Auris Setup — CLAUDE.md

> Status: v1 draft. Written 2026-09-22 from a design session that settled versioning, installer technology, release layout and the private-repo download flow; built the same day (§11). **The full installer is verified on the user's PC** through install, upgrade, repair, change-folder and uninstall; the light installer has been used by the user on published releases (2026-09-30) and works, browser sign-in and pasted-token fallback included (2026-09-30). §11 lists exactly what is and is not verified; what remains undecided is §10. The ecosystem contract this document is bound by is the root `CLAUDE.md` (§3, §4.3, §9).

## 1. Purpose and Scope

Auris Setup installs, upgrades and uninstalls Auris Service and Auris Nexus on a Windows PC, and performs every one-time, administrator-only provisioning step those two components assume already happened (§5). It also owns the **release pipeline** that produces the GitHub release the installers ship in (§3, §8), because the installers and the release artifacts are versioned and named together and cannot drift apart.

Auris Pod firmware is **out of scope** for now: it gets beta releases of its own, separately, and is not installed by Setup.

## 2. Versioning

- **Format**: SemVer 2.0 with a pre-release suffix — tag `v0.1.0-beta.1`, version `0.1.0-beta.1`. Chosen over the looser `v0.1.0beta` because only the hyphenated form sorts correctly in NuGet, MSBuild, Inno Setup and GitHub (`beta.1 < beta.2 < 0.1.0`). `0.x` because the ecosystem is not yet at a 1.0 contract.
- **One shared version for Auris Service, Auris Nexus and Auris Setup**, bumped together at every release: every release ships a matched Service + Nexus pair and the installers for exactly that pair. The single source is `Directory.Build.props` (`Version`); the Inno script and the release script read it from there rather than restating it. Auris Pod firmware versions independently (and separately from `protocol_version`, root §5.6).
- **Variant marker**: every beta is a **Dev-Release** (built with the `Dev-Release` configuration, `src/Auris.Service/CLAUDE.md` §18.3). "dev" is a **file-name** marker, not part of the version: the version stays `0.1.0-beta.1`, the files are `…-0.1.0-beta.1-dev.…` (§3). A normal `Release` variant is not produced during beta — "beta" means still under test, which is exactly what the Dev surface is for.

## 3. Release Layout

One GitHub release per version, tag `vX.Y.Z-beta.N`, flagged **pre-release**, on `JHack93/Auris`. Assets:

| Asset | Content |
|---|---|
| `Auris.Service-<ver>-dev.zip` | Standalone Auris Service (framework-dependent publish output, not installed) |
| `Auris.Nexus-<ver>-dev.zip` | Standalone Auris Nexus (same) |
| `Auris-Setup-<ver>-dev.exe` | **Full installer** — both zips' content embedded, plus the .NET and WebView2 installers (§6); works offline |
| `Auris-Setup-Light-<ver>-dev.exe` | **Light installer** — same install logic, downloads the two zips from *this same release* (§7) |
| `SHA256SUMS.txt` | SHA-256 of every other asset |

Language packs are **not** among these assets: they live in their own `languages` release, versioned apart from the app (§10.1).

The light installer has the expected SHA-256 of both zips **compiled into it** at release-build time and refuses a download that does not match, so a replaced or corrupted asset cannot be installed. One release per version (rather than separate app and setup releases) is what makes the light installer's target unambiguous: same tag, known file names.

## 4. Technology

**Inno Setup 6**, one `.iss` script with a preprocessor switch producing both the full and the light installer, so the install logic exists once. Chosen over WiX (MSI) because Inno has a native download page (`CreateDownloadPage`) for the light variant, and everything Auris needs beyond file copying (service registration, ACLs, Event Log source, SCM descriptor) is a handful of `[Run]`/`[Code]` steps either way; MSI's advantages (GPO deployment, transactional repair) do not apply to this project.

The installer runs elevated (`PrivilegesRequired=admin`) — installing a service needs it once; nothing Auris runs afterwards does (`src/Auris.Service/CLAUDE.md` §10.7).

## 5. Install Steps

What Setup must do, collected from the component docs that already assume it (each is cited, not restated):

1. **Prerequisites** (§6): .NET 10 runtime(s) and, when missing, WebView2 Runtime.
2. **Files**: Service and Nexus to `{commonpf}\Auris\` (`Service\`, `Nexus\`).
3. **Data directory**: create `%ProgramData%\Auris` with the differentiated ACLs of `src/Auris.Service/CLAUDE.md` §10.5 (state/settings writable only by the service SID and Administrators; `logs\` readable by interactive users; `firmware\`, since 2026-10-03, writable by interactive users for their own files and readable by the service, where Auris Nexus stages Pod firmware).
4. **Service registration**: `AurisService`, Automatic start, running as the virtual account `NT SERVICE\AurisService` (`src/Auris.Service/CLAUDE.md` §10.7). The name is fixed by the code (`Program.cs`, and Nexus's `ServiceStarter.ServiceName`).
5. **SCM descriptor**: grant the interactive users `SERVICE_START`/`SERVICE_STOP` on `AurisService`, which Nexus's startup relies on (`src/Auris.Nexus/CLAUDE.md` §3.4).
6. **Event Log source** `AurisService` (`src/Auris.Service/CLAUDE.md` §10.7, §11; Service disables that sink when the source is missing).
7. **Single-user / multi-user question**, asked during the wizard; the answer is written as `require-active-console-session` into `%ProgramData%\Auris\settings.json` (`src/Auris.Service/CLAUDE.md` §10.2, backlog §15.6). On upgrade, the previous answer is the default.
8. **Shortcuts** for Nexus: a Start menu folder, asked on its own wizard page (default `Auris`, with "Don't create a Start Menu folder"), holding Nexus and the uninstaller; desktop optional. Repair keeps the previous folder. Added 2026-09-25; until then a single shortcut sat loose in the Start menu, and an upgrade deletes it.
9. Start the service.
10. **Package cache** (2026-10-04): the installer that ran is kept as `{app}\Setup\Auris-Setup.exe` (whichever variant,
    so a light installation stays one that needs the internet to modify), and the uninstall entry gets `ModifyPath`,
    `NoModify=0` — Apps & Features' **Modify** — and `AurisInstallerVariant` (`full`/`light`), which Auris Nexus reads to
    download the same variant for an update. A "Modify Auris" shortcut sits in the Start menu folder.

**Upgrade** stops the service, replaces files, runs any major `state.json` migration (`src/Auris.Service/CLAUDE.md` §3.7 — mechanism still open, §10), restarts. Install and uninstall also empty `%ProgramData%\Auris\firmware\` (`provision.ps1`, with Service stopped): nothing staged there outlives its update, and only an administrator can remove every user's files. **Uninstall** stops and deletes the service, removes the Event Log source, files and shortcuts, then **asks whether to delete saved data**; default is keep.

**Clean install and "delete saved data" (2026-10-04).** When `%ProgramData%\Auris` exists, a "Saved data" page right
after the maintenance choice (Repair, Upgrade, Change) or the welcome page (a fresh install over leftovers) offers
"Delete saved data first", off by default, never in `/QUICK`. Both it and the uninstaller's "delete saved data" remove
`%ProgramData%\Auris` and Auris Nexus's data **for the user at the console**, logs included: verified on the user's PC,
neither leaves an Auris trace for that user beyond Setup's own logs in `%TEMP%` (which Windows' storage cleanup removes
over time). Other users' Nexus data is theirs and stays. The per-user half is not done by Setup itself: **with Windows
11's Administrator Protection, an elevated process does not see the user's real profile** — the same path, an isolated
copy — and a deletion from there reports success and removes nothing (found 2026-10-04). `provision.ps1 -Action
RemoveUserData` therefore registers a one-off scheduled task for the console user (interactive, limited rights) whose
encoded command deletes `%LocalAppData%\Auris\Nexus` (retrying while just-closed processes still hold files) and the
`Auris` folder if that empties it, runs it, waits for it and deletes it. Inno's `ExecAsOriginalUser` would do for Setup
but not for the uninstaller, where it is unsupported, so both use the task. Folder deletions from Setup retry for a few
seconds for the same reason (`DeleteFolderPatiently`). Nothing an elevated installer does may assume it sees a user's
profile.

**Coexistence**: during beta only the Dev variant exists, so a normal and a Dev installation never meet; the question is deferred (§10).

## 6. Prerequisites

- **.NET 10**: both apps are published **framework-dependent** — one shared runtime, small artifacts. Setup **must** check and install the runtime itself: the "this app needs .NET" prompt Windows shows only for an interactively launched desktop app; a Windows Service with a missing runtime just fails to start. **Changed 2026-09-24 with Nexus's move to WPF** (`src/Auris.Nexus/CLAUDE.md` §2): read from the published `runtimeconfig.json` files, Service needs `Microsoft.NETCore.App` 10.0 and Nexus now needs **`Microsoft.WindowsDesktop.App` 10.0** as well. Setup therefore installs the **.NET Windows Desktop Runtime** (`windowsdesktop-runtime-win-x64.exe`), which carries the base runtime too — one installer covers both apps — and the "already installed?" check requires both shared frameworks. (Until then it was `dotnet-runtime-win-x64.exe`, `Microsoft.NETCore.App` only, when Nexus ran on Photino.Blazor.) Nexus's publish grew from 6.2 MB to ~30 MB (the Windows SDK projection WPF's BlazorWebView needs), and the minimum Windows moved to **10 2004** (`MinVersion=10.0.19041`). Full installer: bundled Microsoft installer. Light installer: downloaded from Microsoft. **Not yet verified by a real install** — the light variant compiles; a full install on a machine without the Desktop Runtime is the check still owed.
- **WebView2 Runtime** (Nexus): preinstalled on Windows 11; bootstrapped when absent (Windows 10), via Microsoft's Evergreen bootstrapper (full installer: the standalone installer, bundled).

## 7. Light Installer: Downloading From a Possibly-Private Repo

Assets are fetched through the GitHub REST API (`/repos/JHack93/Auris/releases/tags/<tag>`, then each asset with `Accept: application/octet-stream`), because plain browser download URLs do not work for a private repo. Credentials are tried in order, stopping at the first that works:

1. **Anonymous** — works once the repo is public; then no prompt ever appears.
2. **The `gh` CLI's existing login** (`gh auth token`), if `gh` is installed and logged in.
3. **Browser login via GitHub device flow** against a dedicated **GitHub App** (not an OAuth App: an OAuth App would need the `repo` scope, i.e. read/write on every private repo). The App has *Contents: Read-only* and is installed only on `JHack93/Auris`; the installer shows a code, opens `github.com/login/device`, and receives a token scoped to that alone (8-hour expiry). The App's **Client ID** is compiled in — it is public by design; device flow uses no client secret. The App must be registered by the user (§10).
4. **Paste a token** — fallback behind a "use a token instead" link: a fine-grained PAT with *Contents: Read-only* on `JHack93/Auris`.

Any token is held in memory only, sent only to `api.github.com`, and never persisted or logged. Asset downloads follow GitHub's redirect to a pre-signed storage URL **without** the token (`github-download.ps1`); the token reaches that script through an environment variable of the child process, never its command line.

**In `/QUICK`** (§11), every page is skipped except this one, which still appears when neither anonymous access nor
`gh` works: a quick light update on a private repository asks for a sign-in rather than failing. Not yet exercised on a
published release (`src/Auris.Nexus/CLAUDE.md` §13).

The device flow's wait is a bounded poll (GitHub's interval, until the code expires). That is the protocol itself — GitHub has no push for "the user approved" — and it runs inside the installer, not in any Auris component, so root §4.1 is not in play.

## 8. Release Pipeline

A local script under `tools/release/` (PowerShell), run by hand:

1. Read the version from `Directory.Build.props`; refuse if the tag already exists, or if `CHANGELOG.md` has no section for it, no `[<version>]:` link reference at the end pointing at this release's tag (without it the heading renders as plain text), an `[Unreleased]` compare link not starting from this tag, or that section lacks its `<a id="v<version>"></a>` anchor (a line of its own, then a blank line, above the heading), which Auris Nexus's Info page links to (`src/Auris.Nexus/CLAUDE.md` §5.8).
2. `dotnet publish` Service and Nexus with `-c Dev-Release`, framework-dependent.
3. Zip them, compute SHA-256s, write `SHA256SUMS.txt`.
4. Compile both installers with `ISCC`, passing version and hashes.
5. **Signing** — one optional step, disabled for now (§9).
6. `gh release create <tag> --prerelease` with all assets — **only after explicit confirmation from the user**, as with commits: publishing is outward-facing.

**Release notes come from the changelogs (2026-09-29).** The PC software and the Pod firmware are versioned apart, so each has its own: `CHANGELOG.md` at the repo root for Service, Nexus and Setup, and `src/Auris.Pod/CHANGELOG.md` for the firmware (src/Auris.Pod/CLAUDE.md §7.1). Both follow Keep a Changelog, written for users — what changed that a user would notice, not how. Each release script takes its version's section (`tools/release/changelog.ps1`) as the notes, with the fixed install line after it, and refuses to build without one, so an entry is written before a release rather than after. **Known issues (2026-09-29)**: from PC 0.3.0-beta.1 and the firmware release after 0.4.0 on, a version's section may end with a `### Known issues` list — bugs, glitches and unwanted behaviour found and not yet fixed, never missing or planned features. Optional; earlier versions are not back-filled. An issue stays listed in each release until the one that fixes it, where it moves to Fixed. The notes go to `gh` through a file (`--notes-file`): Windows PowerShell 5.1 mangles double quotes inside a native command's arguments (root §7). `-Replace` rewrites the notes along with the assets. Auris Nexus's Info page links to this version's section of `CHANGELOG.md` (src/Auris.Nexus/CLAUDE.md §5.8).

`-LocalVersion <X.Y.Z-beta.N>` (2026-10-04) builds both installers under another version, with no changelog or tag
checks, and can never publish: two such builds are how upgrades and updates are tested on a real PC. Its light
installer looks for a release of that version, so only the full one is usable.

`-Replace` instead rebuilds a release that **already exists**, in place: every asset re-uploaded over the old one, the tag force-moved to the commit they were built from. Same release page and URL. Added 2026-09-22 when the first release shipped a broken light installer and the user wanted that release fixed rather than a new version.

Moving this to a GitHub Actions workflow becomes necessary when signing moves to SignPath (§9), which only signs CI-built artifacts.

## 9. Code Signing

**Not signed during beta** — expect SmartScreen "unknown publisher" warnings. Self-signing was considered and rejected: it removes the warning only on machines that trust the certificate, and trusting it turns the private key into a liability on those machines. Target for the public release: **SignPath Foundation** (free for open-source projects; requires the public repo and a CI build, §8). Nothing done now prevents that switch — signatures are per file, per release.

## 10. Open Items

- ~~Registering the GitHub App for the device flow~~ — **done 2026-09-22** by the user (Device Flow enabled, *Contents: Read-only*, installed on `JHack93/Auris`). Client ID `Iv23liL7t34JiPPi6y2G` is `build-release.ps1`'s default for `-GitHubClientId`. Verified: `POST github.com/login/device/code` with it returns a device and user code. Approval and token exchange verified end to end 2026-09-30 (§11).
- Mechanism for major `state.json` migrations on upgrade (`src/Auris.Service/CLAUDE.md` §3.7, §15.6). **Deferred on purpose (user, 2026-10-02)**: designed and built together with the first major schema bump, not before, since there is nothing to migrate or test it against (`state.json` is at 2.2, every step since 2.0 additive). Until then, **every change to `state.json` must stay additive** (a minor bump); a change that cannot is the trigger to design this first.
- Normal (non-Dev) installer variant and normal/Dev coexistence — after beta (`src/Auris.Service/CLAUDE.md` §18.3).
- Auris Pod firmware beta releases — separate, not part of Setup; built and published by `tools/release/build-pod-release.ps1` (`src/Auris.Pod/CLAUDE.md` §7.1).
- **Optional language packs** (decided 2026-09-24, built 2026-09-25 — see below). ~~Open: an in-app "check for language updates"~~ — **built 2026-10-04**: Auris Nexus offers newer packs and installs them through `/PACKAGES` (§10.1, `src/Auris.Nexus/CLAUDE.md` §11.2).
- **Pre-tick Windows' display language on a fresh install** (user, 2026-10-04, for the next release): a fresh install has no previous languages, so a silent or quick-clicked one ends English-only even on an Italian Windows — found when a silent reinstall left the user's PC without Italian. Tick the pack matching Windows' display language (up its parents, it-IT → it) when there is no previous installation.
- ~~Automatic update of the PC software~~ — **built 2026-10-04**: Auris Nexus downloads the installer and runs it `/QUICK` or with its wizard (`src/Auris.Nexus/CLAUDE.md` §11.2). Live checks owed on the next release (`src/Auris.Nexus/CLAUDE.md` §13).

### 10.1 Language packs (built 2026-09-25; packages layout 2026-10-04)

English is built into Auris Nexus and mandatory. Every other language is a data pack (`src/Auris.Nexus/CLAUDE.md` §9) that **versions on its own**, not with the app: fixing a translation is a new pack, and Auris Nexus offers it by itself (`src/Auris.Nexus/CLAUDE.md` §11.2), with no app release. Language packs are one type of **package** (2026-10-04): the release, index and install folder are generic, so another type would fit beside them.

- **Where packs live**: one rolling GitHub release, tag **`packages`**, marked pre-release so it never becomes "Latest". Assets: `Auris.Language-<culture>-c<contract>-v<version>.zip` (the pack's `pack.json` and `strings.json`) and **`packages.json`**, the index — `{ format: 1, packages: [ { type, id, name, contract, version, asset, sha256 } ] }`. Nothing is ever removed, so an older installer still finds the last pack written for its contract. The earlier **`languages`** release (`languages.json`) is frozen as it is: installers up to 0.6.0 read it, nothing writes it any more. `packages` started (2026-10-04) with `it-c4-v4`, byte-identical to its `languages` copy.
- **English** is published like the others (`en`), its strings built from `UiText.resx` by the publish script (`src/Auris.Nexus/CLAUDE.md` §9). The Languages page lists it first, ticked and greyed out, and it is always installed; the page is skipped when English is the only pack.
- **Publishing**: `tools/release/publish-packages.ps1` (renamed from `publish-languages.ps1`) zips each repo pack (fixed timestamps, so unchanged content gives the same hash), appends new `(type, id, contract, version)` entries to the index, skips one already published unchanged, and **refuses** one already published with different content — bump `version`. It refuses a pack whose contract is not Nexus's current one. `-Publish` uploads the packs first, then the index; outward-facing, so run only on the user's go-ahead.
- **Which pack an installer picks**: for each language, the highest `version` whose `contract` equals the string contract of the Nexus it installs — baked in as `/DStringContract`, read by the release script from `StringContract.cs`. A language with no matching pack is not offered. The pick is `src/Auris.Setup/language-packs.ps1`, shared by both installers, which writes a tab-separated list (UTF-8 **with** BOM, which is what makes Inno's `TStringList.LoadFromFile` read it as UTF-8).
- **Light installer**: after GitHub access, downloads `packages.json` from the `packages` release, picks, and shows the Languages page; the chosen zips come down at the Ready page with Auris itself. Each is checked against the **index's** SHA-256 — the installer cannot carry a pack's hash, since packs are published after it.
- **Full installer**: `build-release.ps1` makes the same pick from the published index at build time and embeds those zips, so it stays offline; its packs are as fresh as its build. A repo pack newer than what is published is warned about, not shipped. No `packages` release → English only, with a warning.
- **Wizard**: a Languages page, after the single/multi-user page (full) or GitHub access (light). Pre-ticked: what the existing installation has, read from `Nexus\Packages\Languages\` — or `Nexus\Languages\` for an installation up to 0.6.0 — before the upgrade wipes it. **Repair / upgrade** skips the page and reinstalls those same languages at their newest matching pack. **Change** and fresh installs show it. A pack no longer offered for the new contract is dropped (logged).
- **Install**: `{app}\Nexus` is wiped as before, and every chosen pack is extracted afresh into `{app}\Nexus\Packages\Languages\<culture>`, so an unticked one simply disappears; uninstall removes them with `Nexus\`. The Nexus zip does not carry `Packages\` (the release script strips it from the publish output).
- **Packages-only update** (2026-10-04): `/PACKAGES=<folder>`, run on the installation's cached Setup by Auris Nexus, which downloaded `packages.json` and the packs it wants into a folder the user can write. Setup does nothing else: `install-packages.ps1`, elevated, trusts nothing in that folder — only known types (`language`), only the installed Nexus's contract, only languages already installed (adding one is not an update), each zip matching the index's SHA-256 and holding exactly `pack.json` and `strings.json`, the pack's own manifest agreeing — and swaps each pack in through a temporary folder. Setup then ends; Nexus reads the result from the packs on disk.
- **Never fatal**: a pack list that cannot be fetched, a download that fails, a hash that does not match — each is reported, and Auris is installed with English for that language.

## 11. Implementation (built 2026-09-22)

| File | Role |
|---|---|
| `src/Auris.Setup/Auris-Setup.iss` | The one Inno script; `/DLight=1` selects the light variant. Every other define comes from the release script |
| `src/Auris.Setup/provision.ps1` | The administrator-only steps of §5 (service, SCM descriptor, data-dir ACLs, `settings.json` bake, Event Log source), idempotent, installed to `{app}\Setup\` so the uninstaller can run it and a human can re-run it elevated |
| `src/Auris.Setup/github-download.ps1` | Light installer's asset download (§7) |
| `src/Auris.Setup/language-packs.ps1` | Picks the language packs for a string contract from the index (§10.1) |
| `src/Auris.Setup/install-packages.ps1` | The `/PACKAGES` mode's checks and install (§10.1) |
| `tools/release/build-release.ps1` | §8; output in `artifacts/release/<version>/` (git-ignored) |
| `tools/release/publish-packages.ps1` | Builds and publishes packages to the `packages` release (§10.1); output in `artifacts/packages/` |
| `tools/release/string-contract.ps1` | Reads Nexus's string contract for the two release scripts |
| `tools/release/changelog.ps1` | One version's changelog section, as release notes, for both release scripts (§8) |

Choices made while building, not discussed beforehand:
- Publish is `-r win-x64 --self-contained false`: the RID drops every other platform's native files (zips: Service 1.4 MB, Nexus 1.7 MB; full installer 34 MB, almost all of it the .NET runtime; light installer 2 MB), still framework-dependent.
- Prerequisites are fetched fresh at each release build and **refused unless Authenticode-signed by Microsoft**. The full installer bundles the WebView2 **bootstrapper**, not the ~170 MB offline installer, so a Windows 10 PC without WebView2 still needs internet for that one step.
- Upgrade wipes `{app}\Service` and `{app}\Nexus` before copying, so no file removed between versions lingers. Nexus is closed (graceful, then forced after 2 s) before install and uninstall.
- The service gets SCM failure actions (restart after 5 s, 5 s, 30 s).
- The installer's icon is the Auris logo (`SetupIconFile`, `assets/brand/auris.ico`, added 2026-09-29); Apps & Features takes Nexus's exe icon, which is the same.
- The Apps & Features entry reads "Auris 0.1.0-beta.1 (Dev)" — the variant is visible there too, not only in the file name.
- `%ProgramData%\Auris` gets inheritance cut, then SYSTEM/Administrators full, the service SID modify, Users read — every file readable by interactive users, writable only by the service and admins (§10.5 of the Service doc restricts only writes).

**First real install (2026-09-22) found one bug, fixed**: the data-dir ACL step applied the root's grant with `icacls /T`, which stripped a pre-existing file's inherited ACEs and then could not give it (OI)(CI) ones, leaving a leftover `.lock` from an earlier console run with an **empty DACL** — Service died at `SingleInstanceGuard` with `UnauthorizedAccessException`, and the SCM reported only a 30 s start timeout. Now: explicit ACEs on the root only, then `icacls <root>\* /reset /T` so everything below inherits. A clean machine would never have shown it; any machine that ever ran Service from a console does.

**Install folder (added 2026-09-22, at the user's request)**:
- The folder is **Auris's alone**: the wizard refuses a drive root, and a non-empty folder that is not the previous Auris installation — because of the next point, and because upgrade wipes `Service\`/`Nexus\` in it. (Interactive only: a `/SILENT` install skips the wizard's check.)
- **Permissions are enforced wherever it is**: if Everyone, Authenticated Users, Interactive, Users or Creator Owner can write the folder, `provision.ps1` replaces its ACL with Program Files' shape (SYSTEM and Administrators full; Users and ALL APPLICATION PACKAGES read/execute) and resets everything under it to inherit. A folder that is already safe — the real Program Files — is left exactly as inherited. The folder holds the service binary *and* the uninstaller an admin later runs elevated, so a writable one is a privilege-escalation path. **Found on the user's own machine**: `<ProgramFiles>` is a hand-made mirror of the standard layout (root §7) and inherits `D:\`'s ACL, which gives Authenticated Users *Modify* — the first install landed in exactly that hole.
- **Upgrade into a different folder** removes the old copy (`Service\`, `Nexus\`, `Setup\`, the old uninstaller files, then the folder if empty) — only after `provision.ps1` has re-pointed the service, so a failed provisioning leaves the old working copy alone.

**Modes for Auris Nexus (2026-10-04)** — what Nexus's updates run (`src/Auris.Nexus/CLAUDE.md` §11.2):
- **`/QUICK`**: a Repair / Upgrade that asks nothing — welcome, maintenance, Tasks (the previous answer is kept), Saved
  data and Finished are skipped, the Ready page is passed by itself (a posted click: one run from inside
  `CurPageChanged` is ignored), and only GitHub access appears, when needed (§7). The window shows progress; at the end
  Setup starts Nexus as the user who ran it. Verified with local builds 0.7.0-beta.91 → .93: no click, 6 s, Service
  restarted, Nexus back.
- **`/PACKAGES=<folder>`**: §10.1. Handled in `InitializeSetup`, which then returns False — so the exit code is always
  that of a cancelled Setup.
- Every run writes a log to `%TEMP%` (`SetupLogging=yes`).

**Maintenance page (added 2026-09-22, at the user's request)** — Inno has no MSI-style maintenance mode, so running Setup over an existing Auris used to go straight to an in-place reinstall with the folder page hidden. Now, when Inno's uninstall entry for this AppId exists, the first page offers:
- **Repair / Upgrade / Downgrade** (label from a SemVer 2.0 comparison of the installed and the installer's version): same folder, and the single/multi-user page is **skipped** — the current answer is kept.
- **Change**: shows the folder page (a move is cleaned up as above) and the single/multi-user page, pre-set to the current answer.
- **Uninstall**: starts the installed uninstaller (with its own delete-data question) and closes Setup.

A **downgrade is warned about, not blocked** (Yes/No, default No) — during beta, going back to test something is legitimate. On a fresh machine the page does not exist and the wizard is unchanged. Silent installs behave as Repair.

**Verified**: both installers compile; the published exe carries `0.1.0-beta.1`; all native Nexus dependencies are in the RID-specific publish; both scripts parse; the SDDL merge produces the expected descriptor against the default SCM shape. **Verified on the user's PC (2026-09-22, full installer)**: fresh install (after the ACL fix) and two in-place upgrades; the service registered as `NT SERVICE\AurisService`, Automatic, running — the first time Auris Service ever ran as an installed service; `settings.json` baked from the wizard answer; `IU` gained `RP`/`WP` with every other ACE untouched; Event Log source registered and written to; the install-folder lock-down triggered on the writable `<ProgramFiles>\Auris` and produced Program Files' ACL; under the service account, 6 audio endpoints enumerated, the Pod discovered over WinUSB, paired, unplugged/replugged, and its pair restored from `state.json` after a restart.

**Verified by the user's maintenance run (2026-09-22)**: Repair (folder and user-mode pages skipped); Change into a new folder (service re-pointed, old folder removed); Uninstall keeping data; fresh reinstall picking the preserved `state.json` back up.

**Bug found by that run, fixed**: the old-folder cleanup read `WizardForm.PrevAppDir`, which on the fresh reinstall — nothing installed — held `C:\Program Files\Auris`, and the log shows the cleanup targeting it. Nothing was there, so nothing was lost; on another machine it could have deleted `Service\`, `Nexus\`, `Setup\` and `unins*` from someone else's folder. The previous folder now comes only from this AppId's own uninstall entry (`InstallLocation`), read once at startup and empty when there is no entry — the same record the maintenance page is built from. **Fix verified the same day** by a second maintenance round: Repair (no cleanup), Change into `C:\Program Files\Auris` (old `D:\` folder removed; no lock-down, the real Program Files being safe), Uninstall launched from the maintenance page, fresh install (no previous-folder cleanup at all).

**Pod-driven mute/volume under the service account**: reported working by the user (2026-09-22), with one Pod-side observation — the first tap after a long idle is lost (`src/Auris.Pod/CLAUDE.md` §8).

**Bug found after publishing `v0.1.0-beta.1`, fixed by `-Replace`**: the light installer failed at the download step. `powershell -File` does not parse a list argument, so `-Assets "a.zip","b.zip"` reached `github-download.ps1` as one string and matched no asset. The script now splits the list itself. Caught twice independently: by a direct run of the script the way the installer calls it, and by the user running the published light installer, which also showed that the access step had already succeeded against the private repo. Verified after the fix, on the published release: download through the `gh` token, GitHub's redirect to storage followed without the token, both zips matching `SHA256SUMS.txt`, and anonymous access answering 404 as a private repo should.

**Light installer verified on the published release (2026-09-22)**, as a fresh install after the user uninstalled: anonymous access 404 (private repo), the `gh` CLI's token 200 so the access page was skipped, both zips downloaded and matched the compiled-in SHA-256, extracted, provisioned (new folder under `<ProgramFiles>` locked down), service running.

**Verified since, by the user**: Nexus starting a stopped service unelevated (2026-09-30, installed 0.3.0-beta.1); uninstall *with* deleting data, reported from an earlier test — the saved Pod was gone after a fresh reinstall; the light installer, run several times on published releases with no problems (reported 2026-09-30).

**Browser sign-in verified 2026-09-30** (0.3.0-beta.2, upgrade over an existing install): anonymous 404, device-flow approval, the returned token 200, then the language index, both zips and the Italian pack downloaded, provisioning run, Nexus launched as the original user, no errors in the log. Getting there needed `gh` truly signed out: `gh auth logout` reported "not logged in" while `gh auth token` still returned a token from two leftover Credential Manager entries (`gh:github.com:JHack93`, `gh:github.com:`), which the installer correctly used; deleting them with `cmdkey /delete` is what made the access page appear.

**Pasted-token fallback verified 2026-09-30**, the same way right after: a fine-grained token with *Contents: Read-only* on `JHack93/Auris`, pasted on the access page — anonymous 404, the token 200 with no device flow, then the same clean download, install and provisioning.
