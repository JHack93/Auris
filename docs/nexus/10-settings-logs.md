# 10. Local Settings, UI State and Logs

Nexus's own settings never travel the pipe ([root §5.2](../root/05-interoperability.md)). Everything lives under **`%LocalAppData%\Auris\Nexus\`** (`Nexus.Debug` for a Debug build, [§3.6](03-lifecycle.md)) — Local, not Roaming: window geometry, theme and the Pods around are tied to this machine and its USB ports.

## settings.json

`Settings/LocalSettingsStore.cs`. The file is a **flat key → value map only**; each key's metadata lives in the catalog in code (`Settings/LocalSettingsCatalog.cs`), so a changed default takes effect instead of being frozen into existing files, and an unknown key is dropped. Write-then-replace, one save at a time: a mirrored setting is set twice at once (by the Settings page and by the mirror's `setting-changed` push), and two saves raced on `settings.json.tmp` until 2026-10-10, putting the page's error panel up. A corrupt or unreadable file is a warning and the defaults, never a failed startup.

**Shape**: the same `SettingInfo`/`SettingCategory`/`SettingOwner`/`SettingScope` Service uses ([root §5.2](../root/05-interoperability.md)), tagged `Owner: Nexus`, so the Settings renderer ([§5.4](05-screens.md)) treats both sources identically. Building against it confirmed the shape fits: `RequiresRestart` is meaningful locally (the developer connection settings; theme and language apply live), and `Category`/`Owner` round-trip because the file stores values only.

**Content** grows as genuine UX needs appear. Today: theme ([§8.2](08-theming.md)), UI size (`nexus.ui-size`: small, medium — default —, large; [§8.10](08-theming.md), window sizes [§3.5](03-lifecycle.md)), language ([§9](09-localization.md)), `nexus.update-check` (every start, daily — default —, weekly, monthly, never) and `nexus.update-download` (when installing — default — or right away) ([§11.1](11-updates.md)), the mirrored logging settings below, and the developer settings of [§7.2](07-release-variants.md). Explicitly **not** a "launch minimized" setting (no tray presence, [§3.1](03-lifecycle.md)).

**Mirrored with Service** ([root §5.2](../root/05-interoperability.md), "Mirrored settings"): `nexus.log-verbosity`, `nexus.log-retention-days`, `nexus.log-max-file-size-mb` are Nexus's copies of Service's `log-*`, declared from the same `Auris.Contracts` `LoggingSettings`. The page shows only Service's row and writes both (`SettingsView`); `SettingsMirror` copies Service's value into the local one after startup, after every reconnect and on every `setting-changed`. A local copy is shown as a row only while Service's catalog is unreachable. The file size is a developer setting (`IsDeveloperTool`), under Logging with the DEV chip, absent from a normal build.

## Restart-required settings

Read once at startup by whichever component owns them; a saved change is *pending*, never half-applied ([root §5.2](../root/05-interoperability.md)). `SettingInfo.RunningValue` reports the value in use — from Service over the pipe, and from `LocalSettingsStore`'s startup snapshot. The row shows "Restart pending — still using X until then".

- Saving or resetting such a setting **asks at once whether to restart**, restarting only what is needed (`Hosting/RestartCoordinator.cs`): a Service setting restarts `AurisService` through the SCM (`ServiceStarter.Restart`, using Setup's granted rights) and Nexus reconnects and refetches; a Nexus setting relaunches Nexus with its own arguments plus `--restarted-from <pid>`, the new process waiting for the old one to exit before taking the single-instance lock.
- **Later** leaves `Components/RestartBanner.razor` up, with **Restart now**, until nothing is pending. Service's catalog is fetched at startup and after every reconnect, so the banner appears without opening Settings.
- **Debug builds** run Service under `dotnet run`, which Nexus cannot restart: the prompt and banner say to restart it by hand and offer only the Nexus restart.
- Verified live in Debug against a dev Service (prompt, banner, Nexus relaunch with a new PID, banner clearing after a manual Service restart). The SCM path passed live on an installed 0.10.0-beta.1 Dev-Release (2026-10-10): `audio-lineage-depth` 4→5→4, each **Restart now** a new Service process, Nexus back by itself with the value in use and nothing pending; the reconnecting and restart banners show only for the moment the Service is down.

## ui-state.json

Where the windows were left is remembered state, not a setting (`State/UiStateStore.cs`), in its own file so `settings.json` holds only what Settings shows: the main window's normal bounds and whether it was maximised, and (developer builds) the trace terminal's layout ([§7.3](07-release-variants.md)). The main window is saved at the end of each move or resize (`WM_EXITSIZEMOVE`, `Hosting/MoveResizeWatcher.cs`), on every maximise/restore, and on close — read before the native window is destroyed, or it saves `0,0,0,0`. It reopens where it was, maximised if closed maximised, or centred on the primary monitor when that place is on no connected display. Write-then-replace, one writer at a time; unreadable means defaults, silently.

## Other files

- `update-cache.json` — what the last successful update check found (`Updates/UpdateCache.cs`, [§11.1](11-updates.md)).
- `updates\` — update downloads, each in its own folder, cleared at every start ([§11.3](11-updates.md)).

**Nothing of Nexus's survives a clean install or a clean uninstall for that user**: Auris Setup removes `%LocalAppData%\Auris\Nexus` (logs included) through a task running as the console user ([setup §5](../setup/05-install-steps.md)). Other users' folders stay.

## Log file

`Hosting/NexusLogging.cs`: Serilog behind `Microsoft.Extensions.Logging`, the same set Service uses, writing `logs\nexus-YYYYMMDD.log`; the console sink stays for `--headless`. Installed first thing in `Main`, before any setting is read, so startup is never unrecorded. Blazor reports a component's unhandled exception through the same abstraction, so a renderer failure is on disk even with no dev tools open; unhandled and unobserved-task exceptions are logged too, and the pipeline is flushed on exit. Nothing silently stops it: the file rolls at its size limit instead of stopping, retention is by age with Serilog's default 31-file count disabled, and Serilog's own failures go to `logs\serilog-selflog.txt`. `NexusLoggingTests` covers all three.
