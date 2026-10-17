# Auris Setup — Index

Installs, upgrades and uninstalls Auris Service and Auris Nexus on a Windows PC, performs every one-time administrator-only provisioning step they assume, and owns the **release pipeline** for the PC software (installers and release assets are versioned and named together). Inno Setup 6 script plus PowerShell helpers in this folder; release scripts in `tools/release/`. Pod firmware is **not** installed by Setup; it has its own releases ([pod §7.1](../../docs/pod/07-toolchain-build.md)).

Bound by the root rules and contracts in [`/CLAUDE.md`](../../CLAUDE.md). Chapters live in `docs/setup/`, one per section number; numbers are stable citation IDs (§1 Purpose and Scope is the paragraph above; §10.1 has its own file, see [root §8](../../CLAUDE.md)).

## Rules that always apply here

- **Nothing elevated may assume it sees a user's profile** — with Administrator Protection an elevated process sees an isolated copy of `%LocalAppData%`. Per-user work runs as the user (scheduled-task pattern, [§5](../../docs/setup/05-install-steps.md)).
- **A released migration step in `migrate-state.ps1` is never edited**; a new major adds a step and a fixture of the old shape ([§5](../../docs/setup/05-install-steps.md)).
- **Publishing a release or packages needs the user's explicit go-ahead**, like a commit.
- **One version for Service, Nexus and Setup**, read from `Directory.Build.props`; never restate it in the `.iss` or scripts.
- **A user-visible change needs its `CHANGELOG.md` entry**, or the release script refuses to build ([§8](../../docs/setup/08-release-pipeline.md)).
- **Test scripts the way the installer calls them** (`powershell -File` does not parse list arguments).

## Chapters

| § | File | Read when | Skip when |
|---|---|---|---|
| 2 | [Versioning](../../docs/setup/02-versioning.md) | Choosing or bumping a version, tag format, the "dev" file-name marker | Anything not about version strings |
| 3 | [Release layout](../../docs/setup/03-release-layout.md) | What assets a GitHub release carries and why one release per version | Install behaviour |
| 4 | [Technology](../../docs/setup/04-technology.md) | Why Inno Setup over WiX; why the installer is elevated | Almost always — a settled choice |
| 5 | [Install steps](../../docs/setup/05-install-steps.md) | What install/upgrade/uninstall does, ACLs, service registration, `state.json` migration, saved-data deletion, the profile-isolation trap | Release building |
| 6 | [Prerequisites](../../docs/setup/06-prerequisites.md) | .NET Desktop Runtime / WebView2 handling, minimum Windows | Anything else |
| 7 | [Light installer](../../docs/setup/07-light-installer.md) | Downloading from the private repo: credential order, GitHub App device flow, token handling (Nexus's firmware download reuses it) | Full installer only |
| 8 | [Release pipeline](../../docs/setup/08-release-pipeline.md) | Running or changing `build-release.ps1`, changelog rules, `-Replace` / `-LocalVersion` | Installer internals |
| 9 | [Code signing](../../docs/setup/09-code-signing.md) | Signing questions: SignPath Foundation, what gets signed, the uninstaller | Otherwise |
| 10 | [Open items](../../docs/setup/10-open-items.md) | Starting Setup work | — |
| 10.1 | [Language packs](../../docs/setup/10.1-language-packs.md) | The `packages` release, pack selection by string contract, `/PACKAGES` updates, publishing packs | App installers without languages |
| 11 | [Implementation](../../docs/setup/11-implementation.md) | Editing the `.iss` or the `.ps1` files: file roles, install-folder lock-down, maintenance page, `/QUICK`, past bugs | Design-level questions |

## Related elsewhere

- Service account, data-dir ACL requirements, single/multi-user setting: [service §10](../../docs/service/10-security.md).
- What Nexus runs Setup for (app and package updates): [nexus §11](../../docs/nexus/11-updates.md).
- Firmware staging folder Setup provisions: [service §23](../../docs/service/23-pod-firmware-update.md).
