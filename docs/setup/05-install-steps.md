# 5. Install Steps

What Setup does, collected from the component docs that assume it (each is cited, not restated). The implementation of each step is [§11](11-implementation.md).

1. **Prerequisites** ([§6](06-prerequisites.md)): .NET 10 Windows Desktop Runtime and, when missing, the WebView2 Runtime.
2. **Files**: Service and Nexus to `{commonpf}\Auris\` (`Service\`, `Nexus\`).
3. **Data directory**: create `%ProgramData%\Auris` with the differentiated ACLs of [service §10.5](../service/10-security.md): state and settings writable only by the service SID and Administrators; `logs\` readable by interactive users; `firmware\` (2026-10-03) writable by interactive users for their own files and readable by the service — where Auris Nexus stages Pod firmware.
4. **Service registration**: `AurisService`, Automatic start, running as the virtual account `NT SERVICE\AurisService` ([service §10.7](../service/10-security.md)). The name is fixed by the code (`Program.cs`, and Nexus's `ServiceStarter.ServiceName`).
5. **SCM descriptor**: grant interactive users `SERVICE_START`/`SERVICE_STOP` on `AurisService`, which Nexus's startup relies on ([nexus §3.4](../nexus/03-lifecycle.md)).
6. **Event Log source** `AurisService` ([service §10.7](../service/10-security.md), [§11](../service/11-logging.md); Service disables that sink when the source is missing).
7. **Single-user / multi-user question**, asked in the wizard; the answer is written as `require-active-console-session` into `%ProgramData%\Auris\settings.json` ([service §10.2](../service/10-security.md)). On upgrade the previous answer is the default.
8. **Shortcuts** for Nexus: a Start menu folder on its own wizard page (default `Auris`, with "Don't create a Start Menu folder"), holding Nexus, the uninstaller and "Modify Auris"; desktop optional. Repair keeps the previous folder.
9. Start the service.
10. **Package cache** (2026-10-04): the installer that ran is kept as `{app}\Setup\Auris-Setup.exe` (whichever variant, so a light installation stays one that needs the internet to modify). The uninstall entry gets `ModifyPath`, `NoModify=0` (Apps & Features' **Modify**) and `AurisInstallerVariant` (`full`/`light`), which Auris Nexus reads to download the same variant for an update.

**Upgrade** stops the service, replaces files, runs any major `state.json` migration (mechanism undesigned, [§10](10-open-items.md)), restarts. Install and uninstall empty `%ProgramData%\Auris\firmware\` (`provision.ps1`, with Service stopped): nothing staged there outlives its update, and only an administrator can remove every user's files. **Uninstall** stops and deletes the service, removes the Event Log source, files and shortcuts, then **asks whether to delete saved data** (default keep).

**Clean install and "delete saved data" (2026-10-04).** When `%ProgramData%\Auris` exists, a "Saved data" page after the maintenance choice (Repair, Upgrade, Change) or the welcome page (fresh install over leftovers) offers "Delete saved data first", off by default, never in `/QUICK`. Both it and the uninstaller's option remove `%ProgramData%\Auris` and Auris Nexus's data **for the user at the console**, logs included — verified on the user's PC to leave no Auris trace for that user beyond Setup's own logs in `%TEMP%`. Other users' Nexus data stays.

**Never assume an elevated process sees the user's profile.** With Windows 11's Administrator Protection an elevated process sees an isolated copy of `%LocalAppData%`; a deletion there reports success and removes nothing (found 2026-10-04). So `provision.ps1 -Action RemoveUserData` registers a one-off scheduled task for the console user (interactive, limited rights) whose encoded command deletes `%LocalAppData%\Auris\Nexus` (retrying while just-closed processes still hold files) and the `Auris` folder if that empties it, runs it, waits, and deletes the task. Inno's `ExecAsOriginalUser` would do for Setup but is unsupported in the uninstaller, so both use the task. Folder deletions from Setup retry for a few seconds for the same reason (`DeleteFolderPatiently`).

**Coexistence**: none — the normal and Dev-Release installers share one AppId, so installing one over the other switches the PC to it ([§2](02-versioning.md)).
