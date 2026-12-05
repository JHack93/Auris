# 11. Implementation

Built 2026-09-22; full installer verified on the maintainer's PC through install, upgrade, repair, change-folder and uninstall, with Auris Service running as `NT SERVICE\AurisService` against a real Pod.

| File | Role |
|---|---|
| `src/Auris.Setup/Auris-Setup.iss` | The one Inno script; `/DLight=1` selects the light variant. Every other define comes from the release script |
| `src/Auris.Setup/provision.ps1` | The administrator-only steps of [§5](05-install-steps.md) (service, SCM descriptor, data-dir ACLs, `settings.json` bake, Event Log source, firmware-folder sweep, `RemoveUserData`), idempotent, installed to `{app}\Setup\` so the uninstaller can run it and a human can re-run it elevated |
| `src/Auris.Setup/github-download.ps1` | Light installer's asset download ([§7](07-light-installer.md)) |
| `src/Auris.Setup/language-packs.ps1` | Picks language packs for a string contract ([§10.1](10.1-language-packs.md)) |
| `src/Auris.Setup/migrate-state.ps1` | The `state.json` major migration of [§5](05-install-steps.md): chained steps, one per major; not installed, run from `{tmp}`. Tested against kept fixtures, through `powershell.exe -File`, by `StateMigrationTests` |
| `src/Auris.Setup/install-packages.ps1` | The `/PACKAGES` mode's checks and install ([§10.1](10.1-language-packs.md)) |
| `tools/release/build-release.ps1` | [§8](08-release-pipeline.md) |
| `tools/release/publish-packages.ps1` | Builds and publishes packages ([§10.1](10.1-language-packs.md)); output in `artifacts/packages/` |
| `tools/release/string-contract.ps1` | Reads Nexus's string contract for the two release scripts |
| `tools/release/changelog.ps1` | One version's changelog section as release notes ([§8](08-release-pipeline.md)) |

## Behaviour worth knowing

- **Upgrade wipes** `{app}\Service` and `{app}\Nexus` before copying, so nothing removed between versions lingers. Nexus is closed (graceful, then forced after 2 s) before install and uninstall.
- SCM failure actions: restart after 5 s, 5 s, 30 s.
- Icon: the Auris logo (`SetupIconFile`, `assets/brand/auris.ico`); Apps & Features takes Nexus's exe icon, the same. The entry reads "Auris 0.1.0-beta.1 (Dev)" — the variant is visible there too.
- **Data-dir ACL**: `%ProgramData%\Auris` gets inheritance cut, then SYSTEM/Administrators full, the service SID modify, Users read — explicit ACEs **on the root only**, then `icacls <root>\* /reset /T` so everything below inherits. (Applying the root's grant with `icacls /T` once stripped a leftover `.lock` from an earlier console run down to an **empty DACL**; Service died at `SingleInstanceGuard` with `UnauthorizedAccessException` and the SCM reported only a 30 s start timeout. Any machine that ever ran Service from a console shows it; a clean one never does.)
- Every run writes a log to `%TEMP%` (`SetupLogging=yes`).

## Install folder

- The folder is **Auris's alone**: the wizard refuses a drive root and a non-empty folder that is not the previous Auris installation (upgrade wipes `Service\`/`Nexus\` in it). Interactive only: `/SILENT` skips the check.
- **Permissions are enforced wherever it is**: if Everyone, Authenticated Users, Interactive, Users or Creator Owner can write the folder, `provision.ps1` replaces its ACL with Program Files' shape (SYSTEM and Administrators full; Users and ALL APPLICATION PACKAGES read/execute) and resets everything under it to inherit. A folder already safe (the real Program Files) is left as inherited. The folder holds the service binary *and* the uninstaller an admin later runs elevated, so a writable one is a privilege-escalation path. Found in practice: a hand-made `Program Files` mirror on a second drive inherits that drive root's ACL (Authenticated Users *Modify*).
- **Upgrade into a different folder** removes the old copy (`Service\`, `Nexus\`, `Setup\`, old uninstaller files, then the folder if empty) — only after `provision.ps1` has re-pointed the service, so a failed provisioning leaves the old working copy alone.
- **The previous folder comes only from this AppId's own uninstall entry** (`InstallLocation`), read once at startup, empty when there is no entry. Never `WizardForm.PrevAppDir`: on a fresh reinstall it held `C:\Program Files\Auris`, and the cleanup targeted a folder Auris never owned (2026-09-22, nothing lost; on another machine it could have deleted `Service\`, `Nexus\`, `Setup\` and `unins*` from someone else's folder).

## Maintenance page and modes

Inno has no MSI-style maintenance mode; when this AppId's uninstall entry exists, the first page offers:
- **Repair / Upgrade / Downgrade** (label from a SemVer 2.0 comparison): same folder, single/multi-user page **skipped** (current answer kept). A downgrade is warned about (Yes/No, default No), not blocked: going back to an earlier release to test something is legitimate.
- **Change**: folder page (a move is cleaned up as above) and the single/multi-user page, pre-set to the current answer.
- **Uninstall**: starts the installed uninstaller (with its own delete-data question) and closes Setup.

On a fresh machine the page does not exist. Silent installs behave as Repair.

Modes run by Auris Nexus's updates ([nexus §11.2](../nexus/11-updates.md)):
- **`/QUICK`**: a Repair / Upgrade that asks nothing — welcome, maintenance, Tasks (previous answer kept), Saved data and Finished are skipped, the Ready page passes by itself (a posted click: one run from inside `CurPageChanged` is ignored), and only GitHub access appears, when needed ([§7](07-light-installer.md)). The window shows progress; at the end Setup starts Nexus as the user who ran it. Verified with local builds 0.7.0-beta.91 → .93: no click, 6 s, Service restarted, Nexus back.
- **`/PACKAGES=<folder>`**: [§10.1](10.1-language-packs.md). Handled in `InitializeSetup`, which then returns False.

## Lessons from verification

- **Setup started from a PowerShell 7 prompt** passed on PowerShell 7's `PSModulePath`, and the Windows PowerShell running `provision.ps1` autoloaded PowerShell 7's `Microsoft.PowerShell.Security` and failed at `Get-Acl` ("Auris was copied, but setting up Auris Service failed", 2026-10-13, 0.12.0-beta.1 before release). Setup and the uninstaller now set `PSModulePath` to Windows PowerShell's own folders at startup (`UseWindowsPowerShellModulePath`); a double-click from Explorer never showed it.
- `powershell -File` does not parse a list argument: `-Assets "a.zip","b.zip"` arrived as one string and matched no asset, breaking the first published light installer (fixed with `-Replace`). Scripts called by the installer split lists themselves; test a script the way the installer calls it.
- Verified on the maintainer's PC as the service account (2026-09-22): 6 audio endpoints enumerated, the Pod discovered over WinUSB, paired, unplugged/replugged, pair restored from `state.json` after a restart; Pod-driven mute/volume working. Nexus starting a stopped service unelevated verified 2026-09-30.
