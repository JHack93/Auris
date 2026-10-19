# Auris Setup

The installer for Auris Service and Auris Nexus, and the release pipeline that produces it.

Design, install steps, security decisions and open items: the chapters in [`docs/setup/`](../../docs/setup/), indexed by **[`CLAUDE.md`](CLAUDE.md)**. This file is a short orientation, not a second source of truth.

## What it does

- Installs Service and Nexus under `{Program Files}\Auris` (`Service\`, `Nexus\`), and locks the folder down if its permissions would let a normal user write to it.
- Installs the prerequisites: the .NET Windows Desktop Runtime (which also covers Service) and, when missing, the WebView2 Runtime.
- Provisions what needs administrator rights once: `%ProgramData%\Auris` with its ACLs, the `AurisService` Windows Service running as the virtual account `NT SERVICE\AurisService` (Automatic start, restart on failure), the start/stop rights Nexus needs on the service, and the Event Log source.
- Asks a single-user / multi-user question and bakes the answer into `settings.json` as `require-active-console-session`. A normal release cannot change it afterwards.
- Optionally installs Nexus language packs, and creates the Start menu folder and shortcuts.
- Handles upgrade, repair, change of folder and uninstall from one maintenance page. Uninstall asks whether to delete saved data (default: keep).

## The two installers

| Installer | Contents |
|---|---|
| `Auris-Setup-<version>[-dev].exe` (full) | Everything embedded, works offline (apart from the WebView2 bootstrapper on a PC without it) |
| `Auris-Setup-Light-<version>[-dev].exe` (light) | Same install logic. It downloads Service and Nexus from the same GitHub release and checks them against SHA-256 values compiled into it. Access to a private repo goes through anonymous access, the `gh` login, a GitHub device-flow sign-in, or a pasted token |

Both are built from one Inno Setup 6 script. Versions are SemVer with a beta suffix (for example `0.1.0-beta.1`), shared by Service, Nexus and Setup. Releases ship the normal variant; a `-LocalVersion` build also makes the Dev-Release, marked `-dev` in the file name only (releases from 0.9.0-beta.1 to 1.0.0-beta.1 published both; earlier betas were Dev-Release only). Both share one AppId, so a PC has one installation and installing the other variant switches it.

## Files

| File | Role |
|---|---|
| `Auris-Setup.iss` | The Inno script. `/DLight=1` selects the light installer, `/DDev=0` or `1` the normal or Dev-Release variant. Everything else is passed in by the release script |
| `provision.ps1` | The administrator-only steps above. Idempotent, installed to `{app}\Setup\` so the uninstaller can run it and a human can re-run it elevated |
| `github-download.ps1` | The light installer's asset download |
| `language-packs.ps1` | Picks the language packs matching Nexus's string contract |

## Building a release

Releases are built by scripts in `tools/release/`, run by hand. Outward-facing steps (`-Publish`, `-Replace`) need an explicit go-ahead.

```
tools\release\build-release.ps1            build both installers into artifacts\release\<version>\
tools\release\build-release.ps1 -Stage Build    only one stage (Build, Package, Release), as a CI step would
tools\release\publish-packages.ps1         build the packages (language packs) and their index into artifacts\packages\
tools\release\build-pod-release.ps1 -Beta 1   Pod firmware (separate from Setup)
```

The version comes from `Directory.Build.props`. You need Inno Setup 6 and, for publishing, the `gh` CLI. The script finds `ISCC.exe` on `PATH`, or else through Inno Setup's own install record. Prerequisite installers are downloaded at build time and refused unless Microsoft has signed them. Builds are not code-signed during beta ([setup §9](../../docs/setup/09-code-signing.md)).

## Status

The full installer is verified on the author's PC through install, upgrade, repair, change of folder and uninstall (with and without data deletion), and the light installer on published releases through all three access paths: the `gh` CLI's login, browser sign-in and a pasted token. A full install on a clean machine without the Desktop Runtime is verified too, and so is an upgrade from 0.14.2 to 1.0 that migrates `state.json`. See [setup §10](../../docs/setup/10-open-items.md) and [§11](../../docs/setup/11-implementation.md).
