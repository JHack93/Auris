# PC Auto-Update and Temp-File Cleanup — Plan

Agreed with the user 2026-10-04. Working plan for this session; the decisions move into the component docs (phase 6)
and this file is deleted once everything is built.

## Decisions

**Updates**
- Two independent flows: **app update** (Service + Nexus, through the installer) and **package update** (packages of
  any type; languages today), no app reinstall for the latter.
- When both are available, only the app update is offered — the installer re-picks the newest packages anyway.
- App update prompt: **Quick** (installer `/SILENT` upgrade; keeps folder, user mode, Start menu folder, packages,
  data) or **Custom** (installer wizard on the Change path, pre-filled). Service and Nexus restarted at the end.
- Same installer variant as the original install: Setup records `full`/`light` in its uninstall entry; Nexus fetches
  that variant from the new release. Light on a private repo signs in inside the installer when needed — the access
  page must appear even in silent mode when no access works (verify in Inno, risk).
- Package update: the cached installer in a **packages-only** mode, one UAC prompt (packs stay machine-wide).
- Packages layout: `{app}\Packages\<type>\<id>\`, today `Packages\Languages\<culture>\`. `pack.json` gains `type`.
  One index `packages.json` (`type` per entry) in a new rolling **`packages`** release. `languages` release frozen
  for older installers; nothing copied over **if** this release bumps the string contract (check; if it does not,
  copy the current packs once).
- Package cache: Setup copies the installer that ran into `{app}\Setup\`, sets `ModifyPath` (Apps & Features
  **Modify**) and a "Modify Auris" Start menu shortcut. Not launched from Nexus.
- Clean install: "Delete saved data" checkbox when existing data is found (fresh install over leftovers, Change path),
  off by default.

**Checks**
- One interval setting (General): every startup / daily (default) / weekly / monthly / never. Measured from the last
  *successful* check. **Check now** on the Info page ignores it.
- Second setting: *download on demand and install* (default) / *download automatically, install on demand*.
- Triggers: Nexus startup (app, packages, firmware); Pod connect (firmware, through the cache); connection restored
  (`NetworkChange.NetworkAvailabilityChanged`) after a failed check. No timers (root §4.1).
- Cache of latest known releases + last successful check, in Nexus's local state. A Pod older than the cached latest
  → online re-check, then offer. A Pod on the cached latest within the interval → up to date, no request. Update
  always fetches the release fresh.
- Offline: never blocks; short timeout; automatic checks fail quietly (logged, offline / no access / rate-limited told
  apart); manual check reports it; cached offer still shown, download failure reported. ETag conditional requests.

**Cleanup**
- Firmware staging: `firmware\{guid}.uf2` (download as `{guid}.part`); Nexus deletes it once `update-firmware`
  answers (Service has loaded the image, `CommandRouter.cs` `FirmwareImage.Load`) or on any failure; startup sweep of
  its own leftovers. No `DeleteOnClose`.
- Installer downloads: `%LocalAppData%\Auris\Nexus\updates\{guid}\`; deleted on failure; swept at the next startup
  (the installer cannot delete itself).
- Setup (upgrade/uninstall, Service stopped): empties `%ProgramData%\Auris\firmware\` and old cached installers.

## Phases

1. **Firmware staging cleanup** (Nexus) — GUID names, delete after answer/failure, startup sweep. Small, standalone.
2. **Packages layout** — `Packages\<type>\` loader in Nexus (`LanguagePack`, `UiLanguage`), `type` in `pack.json`,
   Setup extracts there and reads previous packs from there, `publish-languages.ps1` → packages index/release,
   `language-packs.ps1` generalised. String-contract check.
3. **Setup** — variant recorded, installer cached + `ModifyPath` + shortcut, clean-install checkbox, packages-only
   mode, firmware/old-cache sweep, access page in silent mode.
4. **Nexus update engine** — release catalog for app/packages (sharing `GitHubSource` with firmware), cache +
   interval + network-restored trigger, firmware catalog moved onto it, the two settings, Check now.
5. **Nexus update UI** — notification conditions (app / package), Quick vs Custom prompt, download progress, launching
   the installer, Italian strings (drafted, reviewed by the user).
6. **Docs + changelog** — new Nexus section, Setup §5/§7/§10/§11, root §5.7 cleanup note and §9 item closed,
   `CHANGELOG.md`.

Each phase is reviewed before the next; commits only on instruction.

## Verification

- Unit tests: SemVer ordering with `beta.N`, cache/interval decisions, checksum + cleanup paths, packages index pick.
- Firmware: a real update on the Pod, staging folder empty afterwards; killed Nexus mid-download → swept next start.
- Setup: two locally built versions — quick (silent) and custom upgrade from Nexus, full and light, Modify from Apps &
  Features, clean install, packages-only update; light with `gh` signed out to see the access page in silent mode.
- Offline: network disabled at startup and on Check now; reconnect triggers the missed check.
