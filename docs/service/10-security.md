# 10. Security

**Threat model**: no network exposure by design (the pipe is local-only; explicitly denying remote/network access on it is defense in depth, not the primary control). Primary risk is **other local, non-admin processes/users on the same machine**, and malformed/malicious data arriving from a Pod (or, in debug builds, a debug-bridge client). An attacker who already has local Administrator rights is out of scope — normal Windows security boundary, not something addressed at the application level.

## 10.1 Named Pipe Access Control

Explicit `PipeSecurity`/DACL, never the default. Two layers, both applied:
- DACL restricts connection to the `INTERACTIVE` logon-type group (coarse filter).
- An explicit per-connection runtime check compares the connecting client's session ID against `WTSGetActiveConsoleSessionId()`, rejecting connections from a non-active session — otherwise, on a machine with Fast User Switching or multiple RDP sessions, a backgrounded user's session could still control a device the active user is using.

A refused client is **told why before the pipe closes** (2026-10-16): Service writes one `connection-rejected` event carrying a `ConnectionRejectedInfo` — a `reason` a client acts on (`not-active-console-session`, `unknown-session`) and a `message` for a human — then closes the handle, which leaves the line in the pipe for the client to read. It is always JSON, because no `mode` has been negotiated yet; a raw connection still reads a legible sentence. The write is bounded (1 s) and lands in the pipe's own outbound buffer, so a client that never reads cannot hold the accept loop. Without it, a user on Remote Desktop or in a Hyper-V Enhanced Session (found in the 2026-10-16 clean-machine test) saw only "couldn't connect"; the alternative of Nexus comparing its own session with the console's was rejected because it would duplicate Service's policy and misreport whenever the check is turned off (`require-active-console-session`). How Auris Nexus shows it: [nexus §4](../nexus/04-communication.md).

## 10.2 No Elevation Gate (removed 2026-09-21)

**Auris Service performs no privilege check of any kind on a command.** Elevation is the right boundary for something that touches critical areas of the OS, and this service touches none: it reads and writes the volume and mute of an audio endpoint, and remembers which Pod drives which. Requiring Administrator for a subset of that was measuring the wrong thing — the real question was never "is this caller an admin", it was "should this installation be able to do this at all", and [§18.1](18-release-variants.md) answers that with a build boundary instead.

Removed with it, in the same change: the `Privileged` flag on a command definition, `SettingInfo.RequiresElevation` on the wire (`Auris.Contracts`), `SettingDefinition.RequiresElevation`, and the impersonation `PipeCommandCaller` used to perform. `ICommandCaller` survives with a `Description` and nothing else — a caller is a thing to name in the log, not a thing to authorize. `CommandStatus.Unauthorized` remains declared but is no longer produced by anything.

What is **not** affected: §10.1, the pipe's DACL and the active-console-session check. Those answer "may this local process talk to Auris at all", which is a genuine security question and unchanged.

**`require-active-console-session` is baked at install time (decided by the user 2026-09-21).** Removing elevation briefly left the one genuinely security-relevant setting reachable by any interactive user over the pipe — a real weakening, since that setting decides *who may reach the pipe in the first place*. It is instead **chosen once, by Auris Setup, from a single-user / multi-user question at install**, written into `settings.json`, and not changeable afterwards without editing that file or re-running the installer. A Dev-Release keeps the live toggle.

The mechanism is the same `#if AURIS_DEV_TOOLS` used everywhere else and needs nothing new ([§3.8.1](03-macro-architecture.md), "a definition is the write path, not the value"): the value is read live by `ActiveConsoleSessionAuthorizer` in every build, and only the *definition* — the `get-setting`/`set-setting` path — is dev-only. What makes it a boundary rather than a speed bump is `settings.json`'s existing ACL (§10.5): admin-write-only, so with no pipe path there is no path at all for a normal user.

This is the deployment-configuration property ([§3.8.1](03-macro-architecture.md)'s second tier: admin edits a file, takes effect on restart) obtained without moving the setting into `appsettings.json` and without a second source of truth. The one wrinkle, dev-only and minor: `reset-setting` in a dev build restores the record default of `true`, not the installed value.

A second consequence, smaller: a normal installation cannot *see* the setting either, since `get-setting` is built from the same definitions. The log still records every rejection with its reason (`"client session N is not the active console session M"`), which is the diagnostic that actually matters.

## 10.3 Debug Bridge Hardening

Compile-time exclusion is the primary control, and as of 2026-09-21 it is narrower than it was: `AURIS_DEBUG_BRIDGE` is defined for the `Debug` configuration alone, so neither release variant contains the bridge ([§18.3](18-release-variants.md), [§15.2](15-implementation.md)). In `Debug` builds, the debug pipe's ACL is additionally restricted to the same user account that started the service, so another local account on a shared dev machine cannot inject fake Pod frames into someone else's debug session.

## 10.4 Input Validation and Fault Isolation

- Command parser: bounded line length; a parsing/execution fault stays scoped to the originating UI Pipe Session (structured `try`/`finally` ensures cleanup and deregistration from UI Pipe Registry regardless of outcome) and never propagates to the rest of the service. **No dedicated supervisor (decided 2026-10-01):** structured cleanup covers every exit — expected disconnect errors end a session quietly, anything else is logged, a `finally` always unregisters it, a client that stops reading is cut off by its bounded queue ([§3.10](03-macro-architecture.md)), and an abrupt disconnect releases its trace subscriptions ([§20.4](20-trace-stream.md)). A session holds nothing worth restarting, since a client simply reconnects. The one remaining case, a reply that never comes, blocks only the session waiting for it, and its cause would lie in the component that failed to reply, which a supervisor would hide rather than fix. Evidence: on the installed Service, sessions killed mid-stream while tracing and many one-shot sessions beside a long-lived one left no trace in the log and no effect on later sessions. Reopen if a fault in one session is ever seen to reach another or the service.
- USB/debug frame parsing: validate frame length and `protocol_version` before trusting content. A malformed frame from a given Pod is a soft error scoped to that Pod's PodLink — it results in disconnection or a "warning" state ([§6.2](06-entity-lifecycle.md)) for that Pod only, never a crash affecting other Pods or the service as a whole.

## 10.5 Persistence and Log File Protection

`%ProgramData%\Auris` ACLs are differentiated by subfolder/file:
- Configuration/state (`state.json`) and service settings (`settings.json`, [§3.8](03-macro-architecture.md)): write restricted to the service account and Administrators; regular interactive users get no write access, preventing config tampering that bypasses the pipe's own authorization entirely.
- Logs (`logs\`): read granted to regular interactive users (so Auris Nexus, running unprivileged, can read them directly — [§11](11-logging.md)), write restricted to the service.
- Firmware staging (`firmware\`, added 2026-10-03, [§23](23-pod-firmware-update.md)): the inverse of `logs\`. Interactive users may create files and change only their own (CREATOR OWNER), so Auris Nexus can stage an image and one user cannot replace another's; the service account only reads. Provisioned by Auris Setup (`src/Auris.Setup/provision.ps1`, `Initialize-FirmwareStaging`). Nothing in it outlives its update: Nexus deletes what it staged once `update-firmware` answers — Service reads the whole image at that moment — and Setup empties the folder on install and uninstall ([nexus §11.3](../nexus/11-updates.md)).

## 10.6 Accepted Residual Risk

USB serial-number spoofing (a custom device presenting an already-known serial) requires physical access to the machine to plug in a device — treated as out of scope for v1; an attacker with physical USB access already has bigger problems to exploit than this.


## 10.7 Service Account

Auris Service runs with **least privilege, never as an administrator or LocalSystem**, unless a feature is proven to need more — in which case that is revisited explicitly, not assumed. The chosen identity is a **virtual service account**, `NT SERVICE\AurisService`: no password to manage, and a per-service SID that the installer can grant exactly the access it needs.

What each feature needs under that account:
- **Named pipe server** (§10.1): nothing beyond what a service account already has. The caller impersonation this line used to require `SeImpersonatePrivilege` for is gone (§10.2).
- **`%ProgramData%\Auris`**: the installer creates it and grants write access to the service SID (§10.5).
- **Windows Event Log** ([§11](11-logging.md)): the event source is registered once at install time; writing afterwards needs no elevation.
- **WinUSB device access**: **verified 2026-09-22** under `NT SERVICE\AurisService`, installed by Auris Setup: discovery, session open, hot unplug/replug, and an operational pair after a restart ([setup §11](../setup/11-implementation.md)).
- **Core Audio endpoint volume/mute from a service**: **verified** under `NT SERVICE\AurisService` — enumeration and pairing 2026-09-22, Pod-driven mute/volume reported working the same day, and unplug/disable/rename/port-move plus volume/mute on the installed Service 2026-10-01, and a driver reinstall with a paired endpoint 2026-10-12 ([§17.2](17-audio-endpoint-identity.md)).

Installing/registering the service requires administrator rights once; running it does not.
