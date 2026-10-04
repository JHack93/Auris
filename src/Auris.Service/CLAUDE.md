# Auris Service — Component CLAUDE.md

> Status: **frozen mid-brainstorm snapshot**. This captures everything decided in the architecture brainstorming session so far, deliberately saved before the discussion is finished so nothing gets lost to context degradation. §14 lists everything still open. Do not treat silence on a topic as a decision — if it's not written down here or in §14, it hasn't been decided yet. This document must not contradict the root [`CLAUDE.md`](../../CLAUDE.md); it cites that document's sections rather than restating them, per its own §8 convention. §15 describes the implementation scaffold built from §2–§11 and the provisional choices it made for items still open in §14.

## 1. Purpose and Scope

This document owns the internal architecture of **Auris Service** only: its runtime structure, macro-components, concurrency model, command protocol shape, entity lifecycle, startup/shutdown behavior, testability strategy, security posture, and logging approach. Cross-cutting contracts (event-driven mandate, single source of truth, single command surface, no background database, multi-Pod requirement) are owned by the root document and only referenced here by section number.

## 2. Stack and Hosting Model

- .NET 10, hosted via the **.NET Generic Host** (`Microsoft.Extensions.Hosting`) with `UseWindowsService()`.
- Each major subsystem (USB Watcher, Audio Watcher, Pipe Listener, Orchestrator) runs as its own `BackgroundService` under the host, giving DI, structured startup/shutdown, and logging integration for free.
- Core Audio interop via CsWin32 (root §4.1). WinUSB interop also via CsWin32 for consistency of toolchain — no third-party USB library.

## 3. Macro-Architecture

The service is organized as a set of macro-blocks, each with a well-defined responsibility and an explicit **singleton** or **multiple** cardinality. The **Orchestrator is the single hub**: every other block communicates only with it, never directly with each other (no peer-to-peer wiring between blocks).

### 3.1 Orchestrator — *singleton*

The sole owner of configuration and the current Pod↔Audio mapping (root §4.2, §4.3). Externally it is a single serialized message hub; internally it is decomposed into cooperating sub-modules (plain classes invoked in sequence within the same serial processing loop — not separate concurrency-relevant actors):

- **Device Registry** — owns two sibling top-level collections, `Pods` (keyed by serial number) and `Audios` (keyed by a Service-generated identity GUID, §17 — not the raw Core Audio endpoint ID, which churns across reconnects). Populated from persisted config at bootstrap and from Watcher discovery events, the latter resolved against persisted entries via §17's match cascade before being applied. Exposes direct, autonomous access to individual PodLink/AudioLink instances, independent of whether an AurisPair exists (needed for orphan-device queries, and for the developer commands that address a Pod rather than a pair — injection and tunable overrides, §15.4).
- **Pairing Manager** — the factory and tracker for `AurisPair` instances. Creates an AurisPair by cross-referencing an already-existing Pod and an already-existing Audio entry in the Device Registry; destroys/suspends an AurisPair when disassociated or when a side disappears. Does not create or own Pod/Audio entries themselves. Has no knowledge of UI Pipe Sessions or the pipe.
- **Association Arbiter** — isolated decision logic for conflicts, used by Pairing Manager and Command Router before a change is committed. **Endpoint exclusivity is a fixed rule, not an option**: an audio endpoint is associated with at most one Pod at a time (several Pods driving one card has no real use and only invites conflicting control). The reverse — one Pod driving a *bundle* of mirrored cards — is a possible future feature, deliberately not built now; see §3.13.
- **Command Router** — receives a parsed command (from a UI Pipe Session, via the Orchestrator's mailbox) and resolves its target: Device Registry (direct Pod/Audio-scoped query or developer command), Pairing Manager (association commands), a specific AurisPair (coordinated runtime commands), or Settings Manager (`get-setting`/`set-setting` — §3.8, forwarded, not owned). Performs no authorization of any kind (§10.2): what it can route is what this build declared (§18.1).
- **Event Publisher** — decides what to broadcast to connected clients (via UI Pipe Registry) and what to persist (via Persistence Manager) from a given state change.

### 3.2 USB Watcher — *singleton*

Pure discovery, one direction only: Watcher → Orchestrator. Uses `CM_Register_Notification` (Configuration Manager API) for USB device interface arrival/removal — event-driven, no message loop required (works in a Windows Service, unlike `WM_DEVICECHANGE`). On arrival, it is also responsible for opening the WinUSB handle and constructing the concrete `WinUsbPodTransport`, which it hands to the Orchestrator alongside the discovered serial number as part of the discovery event (see §9 for how this generalizes to the debug bridge). It does not know about pairing, persistence, or business rules.

**Two registrations, not one (added 2026-09-21).** Alongside the interface-class notification above, each opened Pod gets a second `CM_Register_Notification` of type `CM_NOTIFY_FILTER_TYPE_DEVICEHANDLE`, on that Pod's own handle (`DeviceHandleNotification`). It answers a question only the handle's owner can: when something asks to remove or **disable** the device, Windows asks each process holding a handle whether it will let go, and a process that never answers leaves Windows no way to revoke the handle — so it falls back to telling the user to reboot. That is what "Disable device" in Device Manager did to Auris before this existed; an ordinary unplug never asks, because the device is already gone.

Three consequences shape the code, and all three are why this is not simply "handle another event":

- **The answer is given by closing, inside the callback.** A PnP callback blocks the removal until it returns, so `WinUsbPodTransport.CloseForQueryRemove` is synchronous and bounded — cancel outstanding I/O, close both handles, return `ERROR_SUCCESS`. It does not wait for the drain. A transfer still completing comes back as `ERROR_OPERATION_ABORTED` or `ERROR_INVALID_HANDLE`, which the transport already reads as closed, so the read loop ends and the session tears down on its own thread exactly as it would for any other disconnect (§15.2's "a transport that closes on its own is treated as a departure").
- **The registration must never unregister itself.** `CM_Unregister_Notification` waits for running callbacks, so calling it from inside one deadlocks. Disposal belongs to `WinUsbPodTransport.DisposeAsync`, which runs on a teardown thread. This is also why the transport now distinguishes *closed* from *disposed*: a query-remove closes the handles from a thread that cannot finish the job, and the ordinary teardown still has to run afterwards.
- **A vetoed removal has to be reopened by us.** If someone else vetoes after we have already let go, the interface never goes away — so no arrival is ever reported and, without acting, the Pod would stay dead until physically replugged, which is worse than the reboot prompt this replaces. `CM_NOTIFY_ACTION_DEVICEQUERYREMOVEFAILED` therefore posts an *arrival* for that path. Every lifecycle event goes through the same serialized queue as ordinary arrivals and removals, so one can never overtake the other.

**A transfer's own cancellation must not touch a closed handle (fixed 2026-10-01).** After a query-remove the device handle is disposed while the session's read may still be pending; when the session then tears down and cancels that read's token, `CancelIoEx`'s `SafeHandle` overload threw `ObjectDisposedException` out of the token's callback, into the teardown. `Transfer.Cancel` now skips the call once the transport is closed — closing already completed everything outstanding — and tolerates a close landing between check and call. Found by `WinUsbTransportRaceTests`, which drives the transport over `IWinUsbPipes` (`Discovery/Usb/WinUsbPipes.cs`), the seam holding exactly its native calls; the real implementation is those calls moved unchanged.

Registration is **best-effort**: a refusal is logged and the Pod works normally, minus this behaviour. The logic is covered by tests through the `IUsbPodDeviceHandle` seam (`UsbDeviceLifecycle`); the native half was **verified against a real Pod on 2026-09-22** via Device Manager Disable/Enable — clean release, no veto, no restart prompt (§22). The vetoed branch remains unprovoked (§22.3).

### 3.3 Audio Watcher — *singleton*

Pure discovery, one direction only: Watcher → Orchestrator. Subscribes to `IMMNotificationClient` for system-wide endpoint add/remove — **not** for volume/mute changes on a specific endpoint, which is a separate concern (§3.5). Reports endpoint presence changes only, scoped to `DEVICE_STATE_ACTIVE` endpoints (an unplugged/disabled endpoint is simply not reported — mirrors how USB Watcher treats an absent Pod; a *persisted* Audio entity's own absence handling is a Device Registry/§6.1 concern, not the Watcher's). Each arrival carries the endpoint's raw Core Audio ID plus identity metadata (hardware instance ID, Container ID, Flow, FriendlyName) for Device Registry to resolve against persisted entries (§17) — the Watcher itself has no opinion on identity or pairing, same as USB Watcher (§3.2).

Also relays `OnPropertyValueChanged` for the name properties as a refreshed report of **any** known endpoint, paired or not — this rides on the same system-wide `IMMNotificationClient` registration above, not a new per-endpoint subscription. Device Registry uses it to refresh the display names and the persisted identity snapshot (§17.4); names never affect recognition (§17.2). For a currently-paired endpoint, the same event is also what re-triggers `AudioName` (§16.4).

### 3.4 PodLink — *multiple, one per known Pod*

Owns bidirectional communication with one physical (or simulated, §9) Pod and caches that device's last-known state. Exists **independently of pairing** — a connected-but-unassociated Pod still has a live PodLink, because it must be visible in Nexus and on Windows regardless of association state. Its live session activates purely from its own connectivity + protocol-compatibility handshake (root §5.6) — activation does **not** depend on whether it is paired ("anche se celibe"). Depends on `IPodTransport` (abstract) rather than WinUSB directly, so the same class is used whether backed by a real USB transport or the debug bridge's transport (§9). Exposes its state to both its AurisPair (if any) and directly to the Orchestrator.

"Bidirectional" is a transport-level fact, not a symmetric protocol contract: `StateSync` flowing in (Service→Pod) is receive-only for the Pod, and a volume/mute event flowing out (Pod→Service) must only ever originate from genuine user touch — never as a reaction to an inbound `StateSync`. This is a hard invariant, detailed in §3.6 where the echo-suppression mechanism depends on it holding.

**Handshake initiation (decided)**: Service always initiates — it sends `HandshakeRequest` the moment it obtains a fresh transport for a Pod, whether that transport came from a live USB-arrival discovery event or from bootstrap enumeration (§7). Because USB Watcher (§3.2) hands PodLink a newly opened transport uniformly in both cases, this single rule covers "a Pod plugged in while Service is running" and "a Pod already connected before Service started" without a separate code path for either — the Pod itself never has to decide whether to (re-)handshake, it only ever answers. See §16.2 for the exact wire messages and the compatibility-check outcome (`HandshakeRejected`).

### 3.5 AudioLink — *multiple, one per associated Audio endpoint*

Owns manipulation of one specific audio entity (`IAudioEndpointVolume` get/set) — identified by its Service-generated audio ID (§17.1) and opened on whichever raw endpoint that ID currently resolves to — and owns the per-endpoint change-notification registration (`RegisterControlChangeNotify`) — this is the "single card variation" listener, deliberately separate from Audio Watcher's system-wide discovery (§3.3). Unlike PodLink, its live subscription activates only when the pairing is **fully operational** ("a coppia perfettamente funzionante": an AurisPair exists AND the paired PodLink is connected/live) — there is no reason to hold a live Windows subscription open for a card whose Pod isn't there to consume the event. Not instantiated for every system audio device — only for endpoints that are part of an active pairing. Exposes its state to both its AurisPair and directly to the Orchestrator.

### 3.6 AurisPair — *multiple, one per active pairing*

A relationship/wiring layer over a pre-existing PodLink and a pre-existing AudioLink — it does **not** create or own them (Device Registry does). Named `AurisPair` (not the bare `Pair`) to avoid clashing with the many `Pair`-named types already common in .NET/BCL/third-party code. Created and destroyed only by Pairing Manager. Owns:
- A **direct internal channel** between its PodLink and AudioLink for real-time actuation (touch on Pod → set volume on the card; card volume changed → update Pod display) — this hot path does not round-trip through the Orchestrator's mailbox for every tick, both for latency and to avoid flooding the hub with high-frequency human-interaction-scale events.
- Governance of that channel remains with the Orchestrator: only the Orchestrator (via Pairing Manager) can create, destroy, or reconfigure an AurisPair. The AurisPair still reports resulting state changes upward to the Orchestrator asynchronously (non-blocking relative to actuation) for caching, broadcast, and persistence-relevance decisions.
- Deriving the composite operational state sent down to the Pod via `StateSync` (root §5.3) — see §6.5.
- **Echo suppression during Pod-driven edits** (see below) — the other reason the hot-path channel must live here rather than anywhere else: this component is the only one that sees both directions of the loop.

**Echo suppression during Pod-driven edits.** Dragging the Pod's own on-device slider samples touch input into a rapid stream of outgoing volume/mute-change messages. Naively actuating each one on the audio endpoint would trigger Windows' own change-notification callback just as fast, which AudioLink would otherwise turn straight back into a `StateSync` down to the Pod — visibly fighting the finger still dragging it. AurisPair owns a small per-pairing gating state machine to prevent this:

- Normally (no Pod-driven edit in progress), Windows-side changes flow straight through: AudioLink → AurisPair → `StateSync` to PodLink, exactly as otherwise described.
- The Pod firmware brackets *any* user-driven change explicitly — a continuous slider drag and a single discrete mute tap alike, uniformly, so there is one mechanism instead of two: `ChangeStart` (Pod→Service), one or more ordinary volume/mute-changed messages while the interaction continues, then `ChangeEnd`. See §16.1/§16.3 for the exact wire messages.
- On `ChangeStart`, AurisPair still actuates every incoming change on the real audio endpoint in real time (the device must track the finger live) but **suppresses only the resulting AudioLink→Pod feedback** for the duration — actuation is never throttled, only the echo is. The one refinement (2026-10-01, §4 "Backpressure"): when volume values pile up in the mailbox faster than the endpoint takes them, only the newest queued one is written. That is not throttling — with no backlog every value is written, and a value with a newer one already waiting behind it is stale; the Pod's own mirror keeps the newest value for the same reason. Skipped values are still traced, at frame level, as superseded (§20).
- Suppression lifts on `ChangeEnd`, or — for robustness against a lost `ChangeEnd` frame (dropped USB packet, Pod reset mid-drag) — on a **sliding timeout measured from the last state packet received** (`change-timeout-ms`, §3.8.1), not a fixed deadline from `ChangeStart`, so a slow, deliberate drag isn't cut off early. **The timeout path sends the authoritative `StateSync` too**, exactly as a real `ChangeEnd` does (stated explicitly 2026-09-19; it was previously only implied by "suppression lifts"). Closing the bracket silently would leave the Pod stale from a frame Service already knows is lost, and would push recovery onto the Pod's own slower resync wait (§16.6) when this side could close it sooner.
- The moment suppression lifts (either path), AurisPair sends exactly one authoritative `StateSync`, read from AudioLink's current (real, settled) value — reconciling any drift between what the Pod displayed live and what Windows actually ended up with. Accepted tradeoff: a genuinely external, concurrent change on the same endpoint (another app, Windows' own mixer) during the gesture window only becomes visible to the Pod at this final resync, not immediately — distinguishing "echo of our own actuation" from "an unrelated concurrent change" would require fragile correlation logic Core Audio doesn't support natively, so the whole window is suppressed rather than attempting that.
- A command arriving via the pipe (Nexus/PowerShell) for the same Pod while a change is in progress needs no special handling: its effect is actuated immediately like any other write, its confirmation is subject to the same suppression as everything else, and the final resync reflects the true merged outcome regardless of who caused it.
- A stray `ChangeEnd` with no matching `ChangeStart` (duplicate, reordering) is a harmless no-op, consistent with the general soft-error handling for malformed/out-of-sequence input (§10.4).
- Scoped per AurisPair — a bracketed change on one Pod's slider never affects any other pairing.

Uses two Pod→Service message types in the v1 control-channel catalog — see §16.1 for the full catalog.

**Hard invariant, not just a mechanism detail**: `StateSync` (Service→Pod) is receive-only from the Pod's perspective — the Pod applies it to its own display and nothing more. The Pod emits an outgoing volume/mute event **only** as a direct result of genuine user touch input, never as a reaction to having received or rendered a `StateSync`. This is non-negotiable: relax it even slightly and the echo loop this whole mechanism exists to prevent simply reforms one level up. It is bilateral with Auris Pod's own doc once it exists (root §8 permits direct sibling references for genuinely bilateral contracts, same as the USB protocol itself) — must be written there explicitly, not left implicit in firmware behavior.

### 3.7 Persistence Manager — *singleton*

Client(Orchestrator)/Server(Persistence Manager) relationship — called only by the Orchestrator, which is already serialized, so Persistence Manager needs no concurrency logic of its own. Reads/writes `%ProgramData%\Auris\state.json` (root §4.4) atomically (temp file + rename). Persists only associations, custom names, and profile-like settings — **never** live hardware state (volume/mute level), which is always reconstructed from hardware at reconnect (root §5.5).

**Schema versioning (decided).** `SchemaVersion` is a `Major.Minor` pair, not a flat integer, because these two kinds of change carry genuinely different risk and are handled by different owners:
- **Minor bump — additive only, self-healed by Service at ordinary startup.** A new optional field or entity type, defaulted when absent. No explicit migration code: a lenient deserializer (ignore unknown fields, default missing ones) handles it. Because minor bumps are *defined* as additive-only, this is also forward-compatible for free — an older Service reading a newer-minor file (e.g. after a downgrade) just ignores fields it doesn't recognize rather than erroring.
- **Major bump — breaking change, owned by the installer.** A field renamed, restructured, or repurposed (e.g. the audio-bundle future feature, §3.13, would need one — the association target would change from "one endpoint ID" to "one endpoint ID or one bundle ID"). Migration is a one-time, install-moment operation performed by the (not yet built, §15.6) installer, not by Service's own startup path — it already runs elevated, and it already knows "this is an upgrade" for free, unlike Service's own ordinary restart path which must not re-run migration logic on every boot.
- **Fail-fast/quarantine remains the fallback** for what neither tier covers: a corrupt file, or a major-version file encountered directly by Service without a successful installer migration having run first (dev/manual deployment with no installer involved, or a failed migration step). Service refuses to start with an explicit error rather than guessing.

This is deliberately more elaborate than the wire protocol's flat, exact-match `protocol_version` (root §5.6) — that version reconciles two independently-updated external parties (PC software and Pod firmware) where a wrong compatibility guess risks real hardware misbehavior, so conservative-by-default is correct there. `state.json`'s version only ever describes one program reading its own past output on the same machine, a lower-risk and more mechanically tractable problem that doesn't call for the same conservatism.

### 3.8 Settings Manager — *singleton*

Owns Auris Service's own operational configuration — the runtime settings catalog in §3.8.1, growing as the service grows. Distinct in concern and lifecycle from Persistence Manager (§3.7): Persistence Manager owns *what the service has learned/decided at runtime* (Pod/Audio/Pair mappings), Settings Manager owns *how the service itself should behave*. **Not install-time-only**: any setting must be readable and changeable at runtime via the same command surface Nexus/PowerShell already use (§5) — e.g. `get-setting --key log-verbosity`, `set-setting --key log-verbosity --value debug` — not just editable by hand at install time. Backed by its own file, `%ProgramData%\Auris\settings.json`, kept separate from `state.json` precisely because the two have different write patterns and different owners of intent. Gets the same restrictive write ACL as `state.json` (§10.5), so the file cannot be edited around the command surface. Over the command surface itself there is no per-setting gate: elevation was removed entirely on 2026-09-21 (§10.2), and a setting that should not be in a normal user's hands is simply not declared outside a Dev-Release build (§18.1) rather than declared-and-refused.

Because settings can now be changed by concurrent commands from multiple connections (Nexus + PowerShell at once, same concern as §4), Settings Manager gets its **own serialized mailbox**, same as Persistence Manager's caller and every AurisPair — single owner per invariant (§4) applies here too, it just happens to be a different owner than the Orchestrator.

Two distinct relationships, not a contradiction:
- **As a command target**: Command Router (§3.1) is a Client of Settings Manager (Server) for `get-setting`/`set-setting` commands arriving on the pipe — exactly the same Client/Server shape already used for Persistence Manager. Orchestrator dispatches to it but does not own its state.
- **As a passive configuration source**: internal consumers that just need a current value (the logging subsystem at startup, for instance) can depend on Settings Manager directly via DI, without going through the pipe/Orchestrator machinery at all.

This does not violate the "Orchestrator is the single hub" principle (§3) for *business/device* state (root §4.2) — Settings Manager's state is service configuration, a different domain, and Orchestrator only ever forwards to it, never owns it.

A command-driven change (via `set-setting`) is applied and persisted by Settings Manager itself, which then raises an **in-process notification** immediately — no `FileSystemWatcher` needed for this path, since the write originates inside the same process. A `FileSystemWatcher` would only matter for detecting an out-of-band manual edit to `settings.json` while the service is running (bypassing the sanctioned command surface entirely). **Not supported (decided 2026-10-01).** Only an administrator can edit the file (§10.5), so a hand edit is a deliberate admin act, and it takes effect on the next Service start, the same contract as the deployment tier (§3.8.1). A watcher would have to tell Settings Manager's own atomic writes apart from foreign ones, debounce `FileSystemWatcher`'s repeated and premature events with a timer (root §4.1), and decide what a half-written or invalid edit means, all for a path a restart already serves. **Rule: stop the Service before editing `settings.json` by hand.** An edit made while it runs is not merely deferred: the next `set-setting` or `reset-setting` rewrites the whole file from the in-memory settings and silently discards it. Auris Setup already follows this rule, writing the console-session choice at install rather than under a running Service.

#### 3.8.1 Configuration Tiers and Settings Catalog

Everything configurable belongs to exactly one tier:

| Tier | Where | Changed by | Takes effect |
|---|---|---|---|
| **Runtime settings** | `settings.json`, owned by Settings Manager | `set-setting` / `reset-setting` over the pipe (Nexus or PowerShell) | Live, unless a setting says otherwise |
| **Deployment configuration** | `appsettings.json` next to the binary | An administrator editing the file | Service restart |
| **Constants** | Code | A code change | Next build |

Runtime settings — **implemented (2026-09-14)**, `SettingsManager.Definitions`:

| Key | Category | Default | Build | Notes |
|---|---|---|---|---|
| `log-verbosity` | Logging | `information` | all | Minimum level of the rotating file log. **Mirrored** with Auris Nexus (root §5.2): key, levels, default and wording come from `Auris.Contracts` `LoggingSettings`, shared with Nexus, which shows it as one row and writes both |
| `log-retention-days` | Logging | `14` | all | **Age, in days**, after which a log file is deleted (`retainedFileTimeLimit`) — until 2026-09-23 this was passed as a *file count* despite its name, and Serilog's own 31-file default is now disabled explicitly so size-rolled files never count against it. Serilog's file sink cannot change this live, so a change rebuilds the whole pipeline (`LogFileSinkBinder`, swapped into `Serilog.Log.Logger`). Mirrored like `log-verbosity` |
| `log-max-file-size-mb` | Logging | `10` | **dev only**, `IsDeveloperTool` | Roll to a new file when reached (`rollOnFileSizeLimit` — without it, until 2026-09-23, reaching the limit **stopped the log until midnight**); same live-rebuild note as above. Mirrored |
| `event-log-verbosity` | Logging | `warning` | **dev only**, `IsDeveloperTool` | Threshold for the Windows Event Log channel (§11); a change rebuilds the whole pipeline like the rows above. Has no effect while the source isn't registered. Service-only (Nexus has no Event Log channel) |
| `change-timeout-ms` | Developer | `1500` | **dev only** | Sliding timeout of echo suppression (§3.6); `AurisPair` reads it live (a `Func<TimeSpan>`, not a captured value) so a change applies the next time the bracket timer is (re-)armed. One of Service's own calibrations (§18.2): the value exists in `ServiceSettings` in every build and the default is what a normal installation runs on — it is the *definition*, and therefore the ability to read or change it over the pipe, that lives inside `#if AURIS_DEV_TOOLS` |
| `require-active-console-session` | Developer | `true` | **dev only** | Security control of §10.1; `ActiveConsoleSessionAuthorizer` reads `ISettingsManager.Current` live, per connection, **in every build**. A normal installation has the value chosen once by Auris Setup (single-user / multi-user) and no pipe path to change it; only a dev build carries the definition that makes it live-toggleable (§10.2) |

**Developer tunables (2026-09-24, backlog D3).** Besides the rows above, a dev build declares fourteen more `Developer` settings, each a former constant whose default is the old value (`ServiceSettings`, `docs/clipboard/hardcoded-values-survey.md`):
- **Shutdown:** the four SCM phase hints of §8.
- **Pipe sessions:** the per-session queue capacity, the close timeout and the command line limit (`pipe-max-line-bytes`). Only Service enforces a line limit; Nexus reads replies unbounded, so the limit is not mirrored.
- **Pods and USB:** the Pod send-queue capacity, the Pod detach drain and the WinUSB close drain.
- **Diagnostics:** the `list-rejected` capacity.
- **Audio:** the hardware-lineage depth (§17.3).
- **Debug bridge:** the preamble timeout, only in `AURIS_DEBUG_BRIDGE` builds.
- **Firmware update (2026-10-03, §23):** `firmware-loader-ack-timeout-ms` (2000, how long a Pod has to answer `EnterLoader`), `firmware-loader-wait-timeout-s` (300, how long an update waits for the user's BOOT + RESET) and `firmware-restart-timeout-s` (30, from the reboot into the new image until it handshakes; also bounds the loader appearing after an ack). Scope `PodService`; read when an update starts.

The host's own shutdown cap cannot be one of them, because the host reads it before `settings.json` is loaded. It is deployment configuration instead (`Auris:ShutdownTimeout`), raised from 15 s to 20 s so it covers the 17 s the hints add up to.

**Restart-required settings read the startup snapshot.** `ISettingsManager.Startup` holds the settings as loaded at start and is never replaced; `Current` holds what is saved. A capacity, the line limit and the lineage depth are read from `Startup`, so a change never reaches a running component; everything else is read from `Current` at the moment of use and applies live. `get-setting` reports a restart-required setting whose two differ with `RunningValue` (root §5.2).

**Categories (2026-09-24):** a developer setting that belongs to a user topic stays in that topic's category, flagged `IsDeveloperTool` (the two Logging rows); one with no user topic goes to `Developer` (the last two). The `Protocol` and `Security` categories those two used to have were removed from `SettingCategory` (root §5.2).

**Scopes (2026-09-24, backlog D4):** every `Developer` setting carries a `SettingScope` (root §5.2), which Nexus uses as its sub-heading. `Service`: the four `shutdown-*` budgets, `audio-lineage-depth`, `rejected-devices-capacity` (Service's own diagnostics buffer — Nexus only reads it through `list-rejected`). `PodService`: `change-timeout-ms`, `pod-send-queue-capacity`, `pod-detach-drain-ms`, `usb-close-drain-ms`, `debug-bridge-preamble-timeout-ms`. `NexusService`: `require-active-console-session`, `pipe-session-queue-capacity`, `pipe-session-close-timeout-ms`, `pipe-max-line-bytes`. Settings outside `Developer` carry none.

Every setting is self-describing over the pipe (`SettingInfo`, root CLAUDE.md §5.2) — key, current value, **default** (always `Read(new ServiceSettings())`, one source of truth: the record's own property initializers, never duplicated in the definition), description, **category** and **owner** (root §5.2 — every setting Service returns is `Owner: Service`), **type** (`string`/`number`/`choice`) with its constraint (allowed values or min/max), and requires-restart (every setting above is live; the field exists for a future one that isn't) — so a client builds its settings UI from this instead of hard-coding anything. `reset-setting --key K` restores the default through the same validated apply path.

A dev-only setting is still absent from the catalog a normal release returns — there is no privilege flag. `SettingInfo.IsDeveloperTool` (added 2026-09-23) and `Scope` (2026-09-24) are display facts only (root §5.2), not access controls.

**A definition is the write path, not the value.** Both dev-only rows above are read normally in every build — `AurisPair` reads `change-timeout-ms` live, `ActiveConsoleSessionAuthorizer` reads `require-active-console-session` per connection. What `#if AURIS_DEV_TOOLS` removes is the entry in `SettingsManager.Definitions`, and with it `get-setting`/`set-setting`/`reset-setting` for that key. So a value can still be **set at install time by writing `settings.json`** and then be immutable for the life of that installation, which is exactly what §10.2 wants for the security control. `settings.json`'s own ACL (§10.5) is what makes that a boundary rather than an inconvenience: it is admin-write-only, so the pipe was the only route a normal user ever had.

Per-Pod values are **not** settings and are not in this catalog — they belong to one Pod rather than to Service's behaviour, and have their own shape and commands (§19).

Deployment configuration (deliberately **not** runtime-changeable): pipe name (changing it live would drop every client and move a security boundary), data directory, handshake timeout, shutdown timeout, simulation switch.

Constants: maximum pipe line length, control-frame size, mailbox capacities.

Pod-facing preferences (brightness, theme, …) are not service settings; they belong to the future Pod configuration payloads carried on the data channel (root §5.3).

### 3.9 Pipe Listener — *singleton, factory only*

Pure accept loop on the named pipe (root §5.2). On each new connection, constructs a UI Pipe Session and registers it with the UI Pipe Registry, then immediately resumes listening. Has no knowledge of Pods, Audio, or Pairs — symmetric in role to USB/Audio Watchers (discovery-only), but for UI-facing clients instead of hardware.

### 3.10 UI Pipe Session — *multiple, one per connected client*

One instance per client connected to the pipe (Auris Nexus, and/or one or more manual PowerShell sessions connected simultaneously — root §5.2 corrected wording). Each owns:
- Its own inbound reader loop, parsing command lines via the shared stateless Command Parser (§5).
- Its own outbound queue (a dedicated `Channel<string>`), so a slow or stuck client cannot block any other connection or the Orchestrator.

Inbound parsed commands go **directly** to the Orchestrator's mailbox (with a reply channel) — not proxied through UI Pipe Registry, which exists only for the outbound/broadcast direction.

### 3.11 UI Pipe Registry — *singleton*

Client(Orchestrator)/Server(UI Pipe Registry) relationship, symmetric to Persistence Manager. Maintains the registry of active UI Pipe Sessions and their negotiated output mode (text vs. structured/JSON+events — §5). The Orchestrator calls into it to broadcast a state-change event to every interested connection; it handles the fan-out mechanics without the Orchestrator needing to know transport details.

### 3.12 Inter-Block Relationship Summary

(Previously an ASCII box diagram here — replaced with a table: a text drawing is neither a real image nor reliably parseable structured text, and it had already drifted out of sync with the prose once before. Everything below is redundant with §3.1–§3.10; this table exists only to make the relationships scannable in one place.)

| From | To | Direction | Nature |
|---|---|---|---|
| USB Watcher (singleton) | Orchestrator | notify-only | discovery event (Pod arrived/left) |
| Audio Watcher (singleton) | Orchestrator | notify-only | discovery event (endpoint arrived/left) |
| Orchestrator | Persistence Manager (singleton) | client → server | read/write `state.json` |
| Orchestrator | Settings Manager (singleton) | client → server | `get-setting`/`set-setting` commands routed by Command Router |
| Orchestrator | UI Pipe Registry (singleton) | client → server | broadcast a state-change event |
| Pipe Listener (singleton) | UI Pipe Registry (singleton) | creates/registers | a new connection arrives |
| UI Pipe Session (multiple) | Orchestrator | direct, with a reply channel | an inbound parsed command |
| Pairing Manager (inside Orchestrator) | AurisPair (multiple) | creates/destroys | factory — does not create or own the PodLink/AudioLink it references |
| Device Registry (inside Orchestrator) | PodLink, AudioLink (multiple) | owns, direct access | independent of whether any AurisPair exists |
| AurisPair (multiple) | PodLink, AudioLink (multiple) | references only | wiring for the direct hot-path actuation channel (§3.6) |

No other communication path exists between blocks — this is the concrete meaning of "the Orchestrator is the single hub" (§3): everything above either talks to the Orchestrator, or (for an AurisPair) to the specific PodLink/AudioLink it was given a reference to, never to another block directly.

Settings Manager (§3.8) is the one deliberate exception to a single fixed relationship: besides appearing above as Client(Orchestrator)/Server(Settings Manager) for command-routed changes, it is also directly injectable by any internal consumer that just needs to read a setting (e.g. the logging subsystem at startup) — not captured as a single row because it isn't a single fixed path.

### 3.13 Future Extension: Audio Bundles (not planned for now)

One Pod controlling several cards kept in sync (an "audio bundle") is a legitimate future feature, deliberately not built and not speculatively prepared in code. Recorded here so its shape is not re-derived later. Renamed from "Audio Group" to "Audio Bundle" (2026-09-14) — reads better for audio and avoids overloading "group" with the Windows security-group sense already used elsewhere in this doc (§10.2).

- **Where it fits**: an `AudioBundle` implements the same endpoint-control abstraction a single AudioLink uses (`IAudioEndpointControl`, §3.5) — internally opens N real endpoints via the existing `CompositeAudioEndpointProvider`, fans writes out to each, merges their notifications into one synthesized stream. AurisPair, the echo-suppression mechanism (§3.6) and the Pod protocol stay unchanged; pairing a Pod with a bundle looks exactly like pairing it with a single card. Confirmed 2026-09-14: this interface boundary is already sufficient for the feature with zero changes needed to AurisPair/AudioLink today — nothing to speculatively prepare in the current code.
- **What it would change**: the association in `state.json` would reference a bundle instead of a single endpoint — a normal schema-version migration (§3.7), not a redesign.
- **Exclusivity extends to bundle membership** (2026-09-14): a card that is a member of a bundle cannot also be directly paired to a different Pod, and vice versa. Same reasoning as single-endpoint exclusivity (§3.1: "several Pods driving one card has no real use and only invites conflicting control") applied to "a bundle and a directly-paired Pod both driving one card" — the same conflict, so the same rule. Mechanically this only widens what the Association Arbiter treats as "already claimed"; not a new mechanism.
- **Bundles may need to mix Flow** (2026-09-14, open, not resolved): "regulate the whole device" — a device's Render and Capture endpoints kept in sync as one control — is a real, wanted case, distinct from the same-flow "mirror" case (e.g. front/back speakers playing the same track in sync). Whether one `AudioBundle` shape covers both or they end up as different variants is undecided.
- **Why it is not trivial** (the decisions to make before building it):
  - *Scalar mirroring, not dB* (2026-09-14, resolved): match what Windows' own 0–100% slider shows (`GetMasterVolumeLevelScalar`), not perceived loudness. A mismatched-hardware bundle producing uneven loudness across members is the user's own problem to own, not Service's to compensate for with dB conversion.
  - *Per-device step quantization* (2026-09-14, open): `SetMasterVolumeLevelScalar` is not infinite-resolution — each endpoint has its own step count (`GetVolumeStepInfo`, not used anywhere in the codebase today), so writing the identical scalar to every member can still settle at slightly different real values per device, exactly as if a human set each one by hand in Windows one at a time — not a gap Service introduces. Candidate approach for the single canonical feedback value sent to the Pod, untested: correlate each member's own event-context GUID (already-threaded inert plumbing, §3.14) with its resulting change-notification to learn that member's real settled value for that specific write, then — once every member's notification for the bracket has echoed back — average across members and send that as the bundle's one `StateSync` value. Cheaper fallback if this proves unnecessary in practice: just report the originally-requested target. Needs testing against real, differently-stepped hardware before committing to either.
  - *Initial reconciliation*: when a bundle is formed with cards at different levels, which one wins.
  - *N-way echo loops*: a change on card A written to B and C must not be mirrored back. Unlike the single-card case (§3.6), a time-window suppression is not enough — but the mechanism it needs (the Core Audio event-context GUID passed to `SetMasterVolumeLevelScalar`/`SetMute`, returned on `OnNotify`) already exists end-to-end as inert plumbing (`AudioLink.SetVolume`/`SetMute` → `WindowsCoreAudioSystem` → `AudioChange.EventContext`, §3.14) — wiring it into active per-member suppression is additive, not new interop surface.
  - *Partial availability*: whether a bundle with one card absent is operational, degraded, or suspended.
  - *Live membership changes*: whether a card can be added to/removed from an already-paired bundle without re-pairing it, and if so how the Pod is told.
  - *Command surface*: pairing to an already-formed bundle needs no new syntax, but *forming/editing* one does (e.g. `create-bundle`, `add-to-bundle`) — undesigned.
- **Effort estimate**: roughly comparable to AurisPair itself, most of it in the policy decisions above and their tests. Explicitly provisional, not a commitment: if it turns out more complex to build well than it is worth when the time actually comes, it can simply be abandoned — nothing in the current architecture depends on it existing.

### 3.14 Future Extension: Selective Change-Bracket Suppression (not planned for now)

Surfaced while planning the real Core Audio backend (docs/clipboard/core-audio-backend.md). Core Audio's `EventContext` GUID (passed to `SetMasterVolumeLevelScalar`/`SetMute`, read back on `OnNotify`) could in principle let Service distinguish its own write from an external one during a change bracket (§3.6) more precisely than the current time-window. It is threaded through as inert plumbing now — generated per outbound write, captured on notify, exposed alongside `AudioState` — so the Core Audio interop layer never needs revisiting for this later, but no suppression logic reads it yet, and none is planned now:

- The gap isn't the GUID itself — it's that `ChangeStart`/`ChangeEnd` (§16.3) deliberately carry no *kind* of change (drag vs. tap, volume vs. mute), by design (§3.6: "brackets any Pod-originated change... uniformly"). Without that, Service has no way to know, while a bracket is open, whether letting an unrelated mute-change reach the Pod mid-drag would help (a mute icon doesn't visually fight a slider position) or hurt.
- Building this properly needs a wire-level `Kind` field on the bracket messages — a protocol change, not just a Service-side one — plus per-property (not just per-pairing) suppression state.
- Effort estimate and shape: comparable to Audio Bundles (§3.13) in that it's a real, boundable feature, not speculative — parked here so its shape isn't re-derived later.

### 3.15 Re-Pairing a Live Pod: Clearing the Old Association's Residue

Implemented 2026-09-21 at the user's direction, after the hazard was reproduced in a test that failed before the fix and passes after it. Re-pointing a live Pod at another endpoint (`pair` on an already-paired Pod) tears down one `AurisPair` and builds another, and the Pod is not consulted about the moment that happens. It can be mid-gesture, and frames it already sent for the old endpoint are in flight. Two problems follow, and each needs its own half of the answer.

**Half one — the Pod is told it is paired with nothing, first.** Before the new pair exists, Service pushes a `StateSync` with `Flags: None`. It is sent from `PairingManager.PairAsync` in the window after the old pair is disposed and before the new one is constructed, so nothing can race it with a contradicting sync. Three things follow that nothing else achieves:

- The Pod hides its controls instead of displaying the old card's volume while already driving the new one.
- The Pod **force-closes any open bracket** (`src/Auris.Pod/CLAUDE.md` §2.7's availability-lost path: it emits its own `ChangeEnd` and swallows Core 1's remaining deltas), rather than carrying a bracket across a change of endpoint.
- Because that bracket is then closed, the new endpoint's values **land on arrival**. Sent while a bracket was still open they would be filtered out as a mid-gesture echo (§16.6), leaving the Pod showing the wrong card until a `ResyncRequest` recovered it.

The full wire sequence on a re-pair is therefore `StateSync{None}` → `AudioName{new}` → `StateSync{Paired|AudioAvailable, new values}`. The middle frame's ordering before the state is §16.4's existing rule, unchanged. A *first* pairing sends no `None` frame, because the Pod is already orphaned and has been told so.

**Half two — Service swallows what was already in flight.** The `None` frame cannot recall a frame the Pod sent microseconds earlier; those still arrive, and by then the new pair may be operational. A new pair that replaces a previous association therefore starts **swallowing input**, and drops everything until the Pod shows a bracket boundary:

- A `ChangeStart` ends the swallow and is honoured — a genuinely new gesture, and the first frame that can only belong to this association.
- A `ChangeEnd` ends the swallow and is dropped: it is the Pod's own force-close of the old bracket, which this pair never saw opened.
- Anything else in between — the drag's remaining `VolumeChanged`/`MuteToggled` — is dropped and logged at debug.

Keyed on a bracket boundary rather than a timer deliberately: it is the same rule the Pod applies to its own residue on both of its session boundaries (`src/Auris.Pod/CLAUDE.md` §2.7), it needs no wire change and no clock, and it cannot mis-fire on a slow gesture the way a duration would. `ResyncRequest` (§16.6) is answered throughout, before the swallow is consulted — it asks for truth rather than delivering stale intent, and the honest answer is the new endpoint's state.

**Only a replacement swallows.** A first-ever pairing has no residue, and unbracketed input stays honoured there, which keeps Virtual Pod's deliberately out-of-order REPL input (§9.1) working as specified. A Pod *reconnect* is not this case either: the pair object survives, and both sides already clear their own state at a transport boundary.

## 4. Concurrency Model

**Principle: single owner per invariant.** Every piece of mutable state has exactly one serialized owner (a `System.Threading.Channels.Channel<T>`-backed mailbox); anything that could conflict with that state is routed through that owner's mailbox and nowhere else. This replaces scattered locks with message-passing, eliminating multi-lock-ordering deadlock risk by construction.

- **Per-AurisPair mailbox**: any command targeting a specific Pod/pairing (mute, volume, association changes for that Pod) is serialized through that AurisPair's (or orphan Pod's) own mailbox. Two connections racing to associate the same Pod to two different cards resolve deterministically — first-come-first-served, both callers get a synchronous, truthful response for what happened when *their* command ran, and the final state is broadcast to everyone via UI Pipe Registry so no one is left with a stale assumption.
- **Cross-Pod conflicts** (e.g. two different Pods claiming the same audio card, rejected by the exclusivity rule — §3.1) must go through the Orchestrator (Pairing Manager + Association Arbiter), the only shared arbiter, never resolved unilaterally by a single AurisPair.
- **Per-connection outbound queue**: isolates slow/stuck clients from each other and from the Orchestrator (§3.10).
- **A connection carries no authority**, so there is nothing to cache or invalidate on one: no command is gated on the caller (§10.2). The per-invocation elevation check this bullet used to describe existed because a long-lived connection must not accumulate privilege; removing the gate removes the problem rather than solving it differently.
- **Settings Manager's own mailbox** (§3.8) serializes concurrent `set-setting` commands the same way an AurisPair's mailbox serializes commands targeting one Pod — a different owner, same principle.
- **Backpressure (decided 2026-10-01).** The one mailbox whose source can outrun its consumer is an AurisPair's, fed by its Pod: each `VolumeChanged` is a Core Audio write (~0.5 ms, more if a call stalls), while USB lets a Pod send roughly 20 000 volume frames a second — a working Pod peaked near 164 under load, a buggy one has no such limit. The pair therefore **coalesces consecutive queued volume values**, actuating only the newest (§3.6). Skipping is nearly free, so the mailbox drains faster than any Pod can fill it, and a backlog never replays as a card that keeps moving after the finger stopped. Nothing else is merged or dropped — mute, bracket boundaries and commands are each meaningful — and a Pod flooding those is a firmware fault the trace (§20) makes visible. Every other unbounded mailbox (Orchestrator, Settings Manager, the discovery event queues) is fed by sources slow and paced from outside — discovery, human commands, a Windows-mixer drag at ~30 events a second — so it stays unbounded. The two bounded queues already have their policies: a Pod's send queue drops the oldest frame, a pipe session's outbound queue disconnects its client (§20.6 for trace lines).

### 4.1 Data Structures and Reference Semantics

- **Keyed lookups use `Dictionary`/`ConcurrentDictionary`, never a linear scan.** Device Registry's `Pods` (by serial) and `Audios` (by Service audio ID, plus a live index by raw endpoint ID — §3.1, §17.1), UI Pipe Registry's active sessions (by connection ID — §3.11), and any other collection that's looked up by identity rather than iterated in full must be a keyed dictionary, giving deterministic O(1) average lookup instead of scanning a list.
- **Pure membership checks use `HashSet<T>`** — e.g. Association Arbiter (§3.1) checking "is this endpoint ID already claimed by some AurisPair" is a set-membership question, not a search.
- **Hold and hand out references to the actual live objects, not copies.** A PodLink/AudioLink/AurisPair instance exists exactly once in memory; Device Registry, an AurisPair, and the Orchestrator's direct-access path (§3.1) all point at the *same* instance rather than each keeping their own snapshot — there is exactly one place state can drift out of sync with itself: nowhere.
- **Caveat that matters more than the rule above**: this only applies *within* the owning component's own thread of execution. The moment data crosses a mailbox boundary (§4) — enqueued as a message for a different single-owner actor to process — it must be either an **immutable value** (a record/snapshot, e.g. the data behind a `list-pods` response) or an explicit one-way handoff of a reference nobody else will touch again, never a mutable reference two mailboxes might both write to concurrently. Sharing a live mutable reference *across* owners would quietly reintroduce the exact races the single-owner-per-invariant principle exists to prevent — "reference over copy" is about avoiding needless duplication within one owner, not about bypassing ownership boundaries.
- **Avoid unnecessary allocation on hot paths** — the AurisPair actuation loop during a drag gesture (§3.6) fires at UI-sampling rates; prefer structs/pooled buffers over allocating a new object per frame there, in a way that would matter far less on a `list-pods`-style cold path.
- Prefer immutable/record types for anything handed out as a query result or event payload (a `list-pods` response row, a broadcast event body) — a caller holding one should never see it mutate underneath it.

### 4.2 Multithreading: Where It Buys Throughput, Where It Breaks Correctness

Real parallelism matters here — but only **across** independent owners, never **within** one. Multithreading and single-owner-per-invariant (§4) are not in tension: the mailbox model is exactly what makes safe parallelism cheap, because each owner already runs on its own task and nothing else touches its state.

- **Where it already pays off by construction**: N Pods scale by running N AurisPairs' processing concurrently on the thread pool — a burst of activity on one Pod never delays another. Every UI Pipe Session's reader/writer runs independently, so one slow client never delays the rest (§3.10). The three independent bootstrap reads (Persistence Manager, USB Watcher, Audio Watcher — §7) run in parallel because they have nothing to contend over until the Orchestrator's single reconciliation step. None of this needs new work — it falls out of the mailbox-per-owner design already in place.
- **Where it must never be introduced**: inside a single owner's serialized stream. The echo-suppression state machine (§3.6) depends on `ChangeStart`/state/`ChangeEnd` being processed in strict arrival order for one AurisPair; Command Router's per-invocation elevation check (§10.2) depends on commands being handled one at a time per target; Association Arbiter's conflict resolution (§4) depends on requests for the same resource being serialized. Parallelizing *inside* any of these would silently reintroduce the exact races §4 exists to prevent — this is a hard boundary, not a tuning knob.
- **Blocking I/O inside a mailbox is a hidden bottleneck, not a performance win**: a synchronous file write in Persistence Manager, or a synchronous WinUSB call in PodLink's real transport, ties up that owner's processing thread for the duration — during which nothing else queued in that same mailbox can proceed. These must be genuinely asynchronous (true overlapped I/O — e.g. binding the WinUSB device handle to the thread pool via `ThreadPoolBoundHandle` rather than a blocking call wrapped in `Task.Run`, which only hides the blocking, it doesn't remove it), so a slow disk or a slow USB round-trip for one Pod never stalls processing for anything else.
- **Don't parallelize speculatively.** The Orchestrator hub was deliberately kept single-threaded because real traffic here is human-interaction scale, not high-frequency (§3) — introducing parallelism there preemptively would trade away the simplicity of "one hub, no locks" for a performance problem that doesn't exist yet. If profiling against real usage ever proves otherwise, that's the trigger to revisit it — not a guess made now.

## 5. Command Surface (Pipe Protocol Shape)

Corrects an ambiguity in the root document (§4.3, §5.2 — now fixed there too): **there is no separate CLI executable or module of any kind.** The named pipe *is* the entire command surface. Manual/ad hoc use means connecting directly to that same pipe (e.g. a raw PowerShell session using `System.IO.Pipes`) — not a different mechanism from what Auris Nexus uses, only a different usage pattern (one-off connection vs. Nexus's persistent one).

- **Syntax**: familiar verb-first command-line style, parsed **server-side** by Auris Service (the client never needs its own parser) — e.g. `list-pods`, `set-name --serial ABC123 --name "Mic Ufficio"`, `get-setting --key log-verbosity`, `set-setting --key log-verbosity --value debug` (§3.8). Modeled after `git`/`netsh`/PowerShell cmdlet conventions.
- **No command is gated on who is asking** (§10.2). A command a normal installation must not run is not declared there at all (§18.1), so the surface a client sees is exactly the surface it may use — `help` is generated from the same declarations and cannot name a command this build does not have.
- **Output modes**: human-readable text by default (key-value blocks, for manual PowerShell use) and a structured/JSON mode for Auris Nexus. Selection:
  - **Connection mode** — `mode --output <text|json>` switches the connection persistently. It is the only thing that decides whether the connection receives pushed `event` lines and in which format. A per-command flag alone could never express that, since events are not replies to any command — which is why the mode is a property of the connection.
  - **Per-command override** — any command may carry `--output <text|json>` to get that single response in the other format (e.g. a one-off `list-pods --output json` piped to `ConvertFrom-Json`). It never affects events.
  - `--output` is a **reserved global option**: the UI Pipe Session consumes and strips it before routing, so no command may declare an option with that name.
  - A request sent as a JSON envelope is always answered with a JSON envelope, whatever the connection mode.
- **Framing**: one message per line (newline-delimited), JSON payload in structured mode. A `type` discriminant (`request`/`response`/`event`) distinguishes an unsolicited push from a command response on the same persistent connection — resolves the root document's §9 open item about pipe wire framing. Only connections in structured mode ever receive `event` lines; a plain manual session doing one command and closing never sees them.
- **Connection lifetime**: a pipe connection is a stream, not per-command request/response — no negotiation happens per command. It stays open until the client disposes it, the client process exits (the OS closes its handles), or the service closes it. Both usage patterns are first-class: persistent (Nexus; required to receive events) and one-shot (open, one command, close — roughly a millisecond locally, fine for scripts).
- **Parser implementation**: **hand-rolled**, with a **declared option schema per command** (name, required/optional, type, allowed values or range). The parser validates against the declaration, rejects unknown options (a typo such as `--serail` must be reported, not silently ignored), and `help <verb>` is generated from the same declaration. `System.CommandLine` was considered and rejected: it is built around a process's own argv, console output and exit codes, while here output goes to a pipe in text or JSON and commands are routed into mailboxes — it would contribute only a tokenizer for a tiny grammar. Parsing stays isolated, so revisiting this if the grammar ever grows (subcommands) remains cheap.
- Multiple simultaneous connections are supported by design (Auris Nexus + one or more manual PowerShell sessions at once) — see §3.8–§3.10 for how the transport layer handles this.

**Command catalog policy**: this document deliberately does **not** try to enumerate the full set of accepted commands upfront — it would be stale the moment the next feature lands. The syntax convention above (verb-first, `--flag value`, established CLI idiom) is what's fixed; the catalog itself grows incrementally, one entry at a time, as each command is actually implemented. Whoever implements a new command adds it to this document (or wherever the catalog ends up living, e.g. a dedicated reference file if the list grows large enough to warrant splitting it out) in the same change — documentation and implementation move together, not documentation-first speculation. Examples given elsewhere in this document (`list-pods`, `set-name`, `get-setting`, etc.) are illustrations of the syntax shape, not a claim that they exist yet.

## 6. Entity Lifecycle and State Model

### 6.1 Persistence Trigger Rule

A Pod or Audio entity starts as **live/ephemeral** — it simply reflects what is currently physically present (from Watcher discovery or bootstrap enumeration) and disappears from the registry the moment it's no longer present. The moment it acquires **any attribute saved to configuration** (an association, a custom name, etc.) it becomes **persisted**: it survives disconnection/absence (shown with the appropriate disconnected/absent state) and is removed from the registry only by explicit user deletion. An entity never touched by configuration simply vanishes when no longer present — there is nothing to remember.

### 6.2 Pod States

Canonical short names (used in code, `list-pods`, and Nexus), each PodLink's own connectivity/handshake fact plus — where noted — a read of AudioLink's current presence relayed live through the AurisPair reference (§6.6), not a fact PodLink stores independently:

| State | Meaning |
|---|---|
| `Handshaking` | Connected, discovered (serial known via USB descriptor or the debug-pipe preamble, §9/§16.2), `HandshakeRequest` sent, no `Handshake` reply yet |
| `Orphaned` | Connected, compatible, no AurisPair — "celibe" |
| `Incompatible` | Connected, `Handshake` completed, `ProtocolVersion` mismatch (root §5.6) |
| `Paired` | Connected, compatible, AurisPair exists and its AudioLink currently reports present — "a regime" |
| `PairedAudioUnavailable` | Connected, compatible, AurisPair exists but its AudioLink currently reports absent — volume/mute controls must not be shown on the Pod's own screen or presented as live-controllable in Nexus, since there is no live counterpart with known current values |
| `Warning` | Connected, malformed/inconsistent data received (§10.4) |
| `Disconnected` | Not currently connected, persisted (§6.1) |
| `Removed` | Explicitly deleted by the user |
| `WaitingForLoader` | A firmware update is waiting for the user to put the Pod into its loader by hand (§23.4). Absent from USB is expected here |
| `Updating` | A firmware update is entering the loader, writing, or restarting the Pod (§23.6). Not a disconnect |
| `InLoader` | A known Pod's boot ROM loader is present with no update running (§23.4) |

The three firmware states (added 2026-10-03) take precedence over everything else in the table: during an update the Pod leaves USB as part of the plan. A Pod in one of them is also kept in the registry while absent, even with nothing saved (§6.1), so an unnamed, unpaired Pod is not announced as removed half way through its update.

`Paired`/`PairedAudioUnavailable` only exist while an AurisPair does — PodLink itself only ever tracks `Handshaking`/`Incompatible`/`Warning`/`Disconnected`/`Removed`/"has a pair or not"; the audio-availability half of those two composite states is always read from the pair, never duplicated onto PodLink.

### 6.3 Audio States

Same relay pattern, mirrored: AudioLink's own presence fact, plus — where noted — PodLink's current liveness read through the AurisPair reference.

| State | Meaning |
|---|---|
| `Idle` | Present, no AurisPair — system-wide discovery only, no live subscription |
| `Active` | Present, AurisPair exists and its PodLink currently reports connected/live — "a regime" (live subscription active, §6.4) |
| `Disconnected` | Absent, AurisPair persisted (§6.1) — the pairing exists, the card is disconnected |
| *(not tracked)* | Absent, unpaired — nothing persisted, nothing to show |

### 6.4 Activation Asymmetry

PodLink's live session activates from its own connectivity + compatibility check alone, independent of pairing. AudioLink's live Windows event subscription activates only once the full chain is operational: an AurisPair exists **and** its PodLink is connected/live. This is intentional, not an oversight — there is no consumer for a card's live events if its Pod isn't there.

### 6.5 Protocol Implication (decided)

Because of the "paired but audio disconnected" state (§6.2), the `StateSync` message (root §5.3 v1 message set) carries an explicit audio-availability flag, not just volume/mute values — the Pod cannot otherwise distinguish "no update because nothing changed" from "no live counterpart exists at all." Confirmed sufficient: the existing 2-bit `Paired`/`AudioAvailable` flag pair already expresses every link-status transition needed — orphaned (`Paired` clear), newly paired (`Paired` sets), audio lost while paired (`AudioAvailable` clears), audio restored while paired (`AudioAvailable` sets). `Paired` clear with `AudioAvailable` set is the one unused combination and must be treated as orphaned regardless, defensively. See §16.1 for the exact field layout. The AurisPair computes and sends this composite state once formed; for an orphan Pod (no AurisPair yet), the Orchestrator (via its direct/autonomous access to PodLink, §3.1) sends the initial "you are orphaned" state right after handshake.

### 6.6 AurisPair Channel State

AurisPair does **not** get its own state by multiplying Pod states × Audio states — that combinatorial information already lives entirely on PodLink and AudioLink (§6.2, §6.3), each reading the other's current fact through the pair. What AurisPair itself concretely owns is the state of **the channel between them**:

- **`Operational`** — both PodLink and AudioLink are currently live; the direct hot-path channel (§3.6) is wired and actively relaying actuation and availability facts in both directions. This is the word `pair-status` (§15.4) already reports.
- **`Suspended`** — either side is currently unavailable; the hot-path channel is torn down and nothing is relayed, but the association persists (§6.1, §15.2) rather than the AurisPair being destroyed.

Orthogonal to `ChannelState`, AurisPair also owns **`IsChangeInProgress`** — the echo-suppression gating flag from §3.6, set between a `ChangeStart` and its matching `ChangeEnd`/timeout. It's a transient flag layered on `ChannelState`, not a separate state value, and it's only ever meaningful while `Operational`.

`pair-status` (§15.4) reports `ChannelState`, `IsChangeInProgress`, and both links' current volume/mute as one composite read — a display projection of what PodLink/AudioLink/AurisPair each already know, not evidence that AurisPair independently tracks Pod- or Audio-shaped state of its own.

## 7. Startup Sequence

0. **Single-instance guard**, before the host is even built. The resources that must never be shared are the data directory (`state.json`, `settings.json`, logs) and the Pods' USB devices — not the pipe name, which is only a configuration value. So the guard is an **exclusive lock on a lock file inside the data directory**, held for the whole process lifetime and released by the OS if the process dies. If it cannot be acquired, the service logs an explicit error and exits with a **non-zero exit code** — no hosted service starts, nothing touches the data directory, and the Service Control Manager sees a failure rather than a clean stop. The pipe's `FirstPipeInstance` check remains as a secondary guard whose error states exactly what it means (pipe name already owned by another process) instead of guessing. Because the lock is scoped to the data directory, a development instance with its own data directory and pipe name may run alongside the installed service. That development identity is what `appsettings.Development.json` supplies — data directory `%LOCALAPPDATA%\Auris\dev`, pipe `Auris.Service.Dev` — and the pipe name is the shared constant `PipeProtocol.DevelopmentPipeName`, which a Debug Nexus connects to by default (`src/Auris.Nexus/CLAUDE.md` §3.6); `DevelopmentIdentityTests` pins the two together. The one thing it cannot share is a physical Pod: WinUSB is exclusive, so a Pod the installed service holds is refused as `in-use` (§15.4, `list-rejected`) until that service is stopped.
1. Persistence Manager load, USB Watcher bootstrap enumeration, and Audio Watcher bootstrap enumeration run **in parallel** — all three are independent, side-effect-free reads.
2. Both Watchers **register for live notifications before enumerating** (not after), so nothing is lost in the gap between "enumerate" and "start listening." Device Registry treats every insertion as an idempotent upsert keyed by serial/endpoint ID, so a live event and an enumeration snapshot for the same device merge safely without explicit buffering.
3. Once all three complete, the Orchestrator cross-references the results in a single serialized step: populates Device Registry (Pods/Audios, live vs. persisted-disconnected), then Pairing Manager reconstructs persisted AurisPairs from the now-populated registry.
4. Only after that does the service move to steady-state event processing.
5. Pipe Listener accepts connections immediately (does not wait for the above) — but Command Router responds to any command received before bootstrap completes with an explicit "service is still initializing" result, rather than silently queuing or refusing the connection.

## 8. Shutdown Sequence

1. Stop accepting new commands on all UI Pipe Sessions (existing in-flight commands are allowed to finish; new ones are rejected immediately with a "shutting down" result).
2. Drain the in-flight command queue, reporting incremental `STOP_PENDING` checkpoints to the Service Control Manager if draining takes noticeable time, bounded by a maximum timeout (proceed with shutdown regardless once exceeded).
3. Once drained, in parallel: (a) tear down each AurisPair's direct channel and tell every PodLink/AudioLink to stop/unsubscribe/close its handle; (b) flush/verify Persistence Manager has saved any pending configuration change. Live hardware state (volume/mute) is never part of this — only associations/names/settings are persisted (§3.7).
4. Push a final "service is stopping" event to every connection in structured/event mode, so Auris Nexus can show a clean disconnected state instead of the pipe simply dying.
5. Stop Pipe Listener, dispose remaining resources, exit.

**`STOP_PENDING` checkpoints — implemented (2026-09-14).** Two distinct budgets are in play, easy to conflate: `HostOptions.ShutdownTimeout` (§15.6, 15s) is a single flat .NET-only cap on how long the Generic Host waits for every `IHostedService.StopAsync` before giving up internally; the SCM's own `dwCheckPoint`/`dwWaitHint` protocol is a **rolling window** instead — each report resets the SCM's countdown to the given hint from that moment. So the actual strategy is "extend by the next phase's expected duration" at each shutdown-phase boundary, not one precomputed total for the whole sequence.

`IShutdownCheckpoint` (`Hosting/ShutdownCheckpoint.cs`) is the abstraction: a no-op (`NullShutdownCheckpoint`, the default in the composition root, §15.1) everywhere except a real installed service, where `AurisServiceLifetime` — a thin subclass of the framework's own `WindowsServiceLifetime` (chosen unsealed for exactly this) — forwards `Report` to `ServiceBase.RequestAdditionalTime`, swallowing `InvalidOperationException` (thrown if the service isn't currently in a pending state) since a missed renewal is never a reason to fail shutdown. `WindowsServiceLifetime`'s own `OnStop` already blocks for up to `HostOptions.ShutdownTimeout` waiting for the host to actually finish — it never renews the SCM checkpoint on its own, which is the gap this fills. `Orchestrator`, `PodWatcher`, `AudioWatcher` and `PipeListener` each call `Report` at the start of their own bounded shutdown work, with the hint sized to that phase specifically (`ShutdownPhaseHints`).

**The hint values themselves are guessed, not measured** (`ShutdownPhaseHints` doc comments carry the same note) — nothing has measured them yet. Both prerequisites now exist (a real Pod, and an installed service since 2026-09-22, `src/Auris.Setup/CLAUDE.md` §11), so this is ready to do: watch Event Viewer's System log (it flags a service that overruns its reported wait hint) during a real stop, ideally with more than one Pod attached, and tighten or loosen the constants based on what actually happens. Tracked in §15.6.

## 9. Testability and the Debug Bridge

- Interface + real/mock implementation pattern applied consistently across handlers for coherence, but the one that actually matters is the Pod/USB boundary — audio interop and the pipe-based command surface (PowerShell itself) are comparatively easy to exercise already.
- **`IPodTransport`** (open/read/write/close) and an **`IPodDiscoverySource`** interface (reports through an `IPodDiscoverySink`: `OnPodArrived(serial, IPodTransport)` / `OnPodDeparted(serial, IPodTransport)`) are the abstraction boundary. **PodLink itself has exactly one implementation** — it never knows or cares whether its transport is real or simulated; only the transport differs. The departure callback carries the transport, not just the serial (§15.2) — a duplicate or rejected connection reporting the same serial can never detach the live session, only its own.
- Multiple discovery sources can implement `IPodDiscoverySource` at once:
  - `UsbPodDiscovery` (real hardware, §3.2) — on by deployment configuration (`Auris:Pod:UsbEnabled`, default on); the test host turns it off so a test run never opens a physical device.
  - `DebugPipePodDiscovery` — wraps an incoming connection on a **dedicated second named pipe** (message-mode, so each write/read is exactly one frame, mirroring USB packet boundaries with no manual length-prefix code), named as the command pipe name plus a fixed `.VirtualPod` suffix (e.g. `Auris.Service.Dev.VirtualPod`) rather than one global constant — a single fixed name would collide between a dev instance, the installed service, and parallel test runs (confirmed 2026-09-14) — in a `DebugPipePodTransport`. Before any protocol traffic flows, the connection carries a small pre-handshake preamble — `VendorId:u16 LE, ProductId:u16 LE, SerialLength:u8, Serial:UTF-8` (confirmed 2026-09-14), and nothing else — which `DebugPipePodDiscovery` reads and strips; this is the debug-pipe analog of the USB descriptor `USB Watcher` reads at real hardware arrival (§3.2), **not** a member of the `Auris.Contracts` control-channel catalog, and `PodLink` never sees it, exactly as it never sees USB enumeration either. Only after stripping the preamble does `DebugPipePodDiscovery` raise the exact same discovery event `UsbPodDiscovery` would — at the same point in the sequence, before Handshake, not after. Supports multiple simultaneous connections, each representing a different simulated Pod (enabling real multi-Pod testing without hardware); each instance requires its own serial, supplied as a required `--serial` argument to `Virtual Pod` (no default, so multi-Pod runs can't silently collide).
  - **Vendor/product identity is validated identically on both backends.** A connecting client (or, for real hardware, an arriving USB interface) whose `VendorId`/`ProductId` doesn't match Auris Pod's known values is never surfaced as a discovered Pod at all — no state, no log noise beyond a debug-level note — mirroring how an unrelated USB device (a mouse) never reaches `USB Watcher`'s callback in the first place, since that registration is already scoped to Auris's own interface. `DebugPipePodDiscovery` has to do this check explicitly (the debug pipe's ACL, §10.3, doesn't scope *what* connects, only *who* can); `UsbPodDiscovery` does the same check for consistency/defense-in-depth even though OS-level interface-GUID scoping (root §2) already filters most of this for free. The shared check belongs in one place both discovery sources call, not duplicated. The actual `VendorId`/`ProductId` values Auris Pod will use are **not chosen yet** — a hardware bring-up decision, tracked in docs/clipboard/winusb-backend.md, not a protocol one. A device revision field (USB `bcdDevice`) was considered and deferred — nothing needs it yet, and the preamble isn't pinned the way `Handshake` is (§16.2), so it can be added later without a redesign.
  - **Connection loss** is detected the same event-driven way as everything else in this design (root §4.1) — a broken pipe fails its pending read/write immediately, no polling needed. `DebugPipePodTransport` surfaces this as a `Disconnected` signal that `DebugPipePodDiscovery` translates into the same loss event `IPodDiscoverySource` already promises, mirroring `USB Watcher`'s `CM_Register_Notification` removal callback for real hardware. No distinction is made between a clean `exit`/Ctrl+C and an abrupt kill of the Virtual Pod process — real USB unplug has no graceful variant either.
- No component downstream ever checks "is this fake" — the knowledge lives entirely in which discovery source produced the event, decided once at startup composition (DI registration), not at runtime. The Orchestrator subscribes to "all registered `IPodDiscoverySource` instances," so it doesn't even need to know how many exist.
- **`DebugPipePodDiscovery` and everything that depends on it is excluded at compile time** in Release builds via a dedicated conditional-compilation symbol (`AURIS_DEBUG_BRIDGE`, distinct from the generic `DEBUG` symbol, so that ordinary debugging doesn't automatically also open the simulator; defined by `Directory.Build.targets` for the `Debug` configuration alone since 2026-09-21, §15.2, §18.3) — not a runtime flag, so the code and its attack surface literally do not exist in either release variant. Also gated behind its own `Auris:DebugBridge:Enabled` setting (off by default; `appsettings.Development.json` turns it on), so an ordinary debug build still doesn't open the bridge unless asked to.
- The debug pipe's own ACL is restricted to the same user that started the service (§10.3).
- **Virtual Pod** — the companion interactive tool under `tools/debug/` (per root §6, "isolated debug/test mini-projects") that connects to the debug pipe and speaks the real control-channel protocol using the same `Auris.Contracts` types real firmware would use (hand-written until `tools/protocol-gen/` exists, §15.6), launched by hand from the developer's own terminal — Service never spawns or manages it. A **console REPL** for v1: the operator types commands (e.g. `ChangeStart`, `VolumeChanged 4200`, `ChangeEnd`, and a manual `Handshake 2 0.1.0` reply — the literal §9.1 catalog, not a `volume`/`mute`-style convenience layer) that fire the corresponding Pod→Service frame — nothing auto-replies, including the Handshake response itself, since a real Pod's firmware is what decides when and how to answer, not a script. Floated as a possible future GUI (mirroring the Pod's own on-device controls — mute area, arc slider) both to exercise/eyeball real-time behavior (e.g. slider dragging) and to automate replies like Handshake that the console form requires typing by hand; not decided (§14). Whether/how it should also mirror the reserved Bulk data channel (root §5.3) is a separate, explicitly paused question — see docs/clipboard/debug-bridge-virtual-pod.md. Lets Pod-handling logic be developed and tested before firmware exists, matching the root document's Service→Pod→Nexus development order. See §9.1 for its command catalog.
- **The console form is a thin protocol surface, not a Pod emulator — deliberately.** It only encodes/decodes frames via `Auris.Contracts` and prints what it receives; it never decides on its own what "a Pod" would do (no auto-reply to `HandshakeRequest`, no timers, no simulated gesture pacing). Every outgoing frame is the direct result of a human typing a command — the human is the emulation, the tool is just the mouthpiece. This is intentional, not a gap to quietly patch with "just auto-reply, it's more convenient": real Pod-like autonomous behavior is exactly what the future GUI form is for (above), and it would replace the human at the console without either side of the debug pipe changing.
- **Shared client library, not duplicated protocol logic (decided).** The debug-pipe client (connect, send/receive, frame encode/decode) lives in its own small library, referenced both by `tools/debug/`'s interactive console host and directly by `tests/Auris.Service.Tests` for scripted, non-interactive scenarios. The "no auto-behavior" rule above describes the console host's UX choice, not a limitation of the library — the library itself is a plain protocol client with no opinion about when to send what, so automated flow tests can drive a full discovery→handshake→pairing→traffic scenario over the real debug-pipe byte path without any human or REPL involved.

### 9.1 Virtual Pod Command Catalog

A **literal 1:1 surface** onto the Pod→Service messages in §16.1 — one command per message, nothing bundled or auto-sequenced. There is no `volume`/`mute`-style convenience command that fires a bracket for you: that would be exactly the automatic "what a Pod would do" behavior §9 already rules out for the console form. Testing a slider drag means typing `ChangeStart`, then each `VolumeChanged` tick one at a time, then `ChangeEnd` — a single discrete tap is the same three commands, per §3.6's rule that *any* change is bracketed, not just a continuous drag. The future GUI (§9) is what fires that whole sequence automatically from one real gesture; the console form never does.

| Command | Sends | Notes |
|---|---|---|
| `Handshake <protocolVersion> <major.minor.patch>` | `Handshake` (0x81) | Manual reply to a received `HandshakeRequest` — never auto-sent |
| `ChangeStart` | `ChangeStart` (0x84) | Opens a bracket — required before any `VolumeChanged`/`MuteToggled`, discrete or not (§3.6) |
| `VolumeChanged <level>` | `VolumeChanged` (0x82) | One tick; send as many as you like while a bracket is open. `<level>` is the literal wire value (`Volume:u16`, §16.1), not a percentage — confirmed 2026-09-14: translation from a human-facing percentage belongs wherever a person actually touches the control (Pod touchscreen firmware today, potentially Nexus later), never in the debug bridge, which exists to exercise the wire protocol directly |
| `MuteToggled <on\|off>` | `MuteToggled` (0x83) | Carries the resulting mute state, matching the wire field |
| `ChangeEnd` | `ChangeEnd` (0x85) | Closes the bracket |
| `ResyncRequest` | `ResyncRequest` (0x86) | Asks for the current state; answered with a `StateSync` unconditionally (§16.6). Standalone — never inside a bracket, and the REPL does not arm it on `ChangeEnd` the way firmware does, since that would be exactly the autonomous "what a Pod would do" behaviour §9 rules out |
| `raw <hex bytes>` | exactly those bytes | Escape hatch for anything not in the catalog above, or for deliberately malformed/out-of-order input |
| `status` | — | Prints what's been sent/received so far this connection; no wire effect |
| `disconnect` / `exit` | closes the pipe connection | Lets connection-loss detection (§9) be exercised deliberately |
| `help` | — | Lists commands |

Command names are case-insensitive but deliberately spelled the same as the protocol message they send, so there's no translation layer to keep in sync as the catalog grows. The REPL never enforces bracket discipline either — you can send `VolumeChanged` with no open `ChangeStart`, two `ChangeStart`s in a row, or a stray `ChangeEnd` — because deliberately producing that malformed/out-of-order input is exactly how §10.4's soft-error handling gets tested.

Every inbound frame (`HandshakeRequest`, `StateSync`, `SetVolume`, `SetMute`, `HandshakeRejected`, `AudioName`, `ServiceStopping`, `PodName`) is decoded and printed — the REPL never reacts to one on its own.
- In-process fake implementations of `IPodTransport`/`IPodDiscoverySource` (no real pipe, direct method calls) additionally cover fast, deterministic automated/unit tests — complementary to, not a replacement for, Virtual Pod (which exercises the real frame encode/decode path).

## 10. Security

**Threat model**: no network exposure by design (the pipe is local-only; explicitly denying remote/network access on it is defense in depth, not the primary control). Primary risk is **other local, non-admin processes/users on the same machine**, and malformed/malicious data arriving from a Pod (or, in debug builds, a debug-bridge client). An attacker who already has local Administrator rights is out of scope — normal Windows security boundary, not something addressed at the application level.

### 10.1 Named Pipe Access Control

Explicit `PipeSecurity`/DACL, never the default. Two layers, both applied:
- DACL restricts connection to the `INTERACTIVE` logon-type group (coarse filter).
- An explicit per-connection runtime check compares the connecting client's session ID against `WTSGetActiveConsoleSessionId()`, rejecting connections from a non-active session — otherwise, on a machine with Fast User Switching or multiple RDP sessions, a backgrounded user's session could still control a device the active user is using.

### 10.2 No Elevation Gate (removed 2026-09-21)

**Auris Service performs no privilege check of any kind on a command.** Elevation is the right boundary for something that touches critical areas of the OS, and this service touches none: it reads and writes the volume and mute of an audio endpoint, and remembers which Pod drives which. Requiring Administrator for a subset of that was measuring the wrong thing — the real question was never "is this caller an admin", it was "should this installation be able to do this at all", and §18.1 answers that with a build boundary instead.

Removed with it, in the same change: the `Privileged` flag on a command definition, `SettingInfo.RequiresElevation` on the wire (`Auris.Contracts`), `SettingDefinition.RequiresElevation`, and the impersonation `PipeCommandCaller` used to perform. `ICommandCaller` survives with a `Description` and nothing else — a caller is a thing to name in the log, not a thing to authorize. `CommandStatus.Unauthorized` remains declared but is no longer produced by anything.

What is **not** affected: §10.1, the pipe's DACL and the active-console-session check. Those answer "may this local process talk to Auris at all", which is a genuine security question and unchanged.

**`require-active-console-session` is baked at install time (decided by the user 2026-09-21).** Removing elevation briefly left the one genuinely security-relevant setting reachable by any interactive user over the pipe — a real weakening, since that setting decides *who may reach the pipe in the first place*. It is instead **chosen once, by Auris Setup, from a single-user / multi-user question at install**, written into `settings.json`, and not changeable afterwards without editing that file or re-running the installer. A Dev-Release keeps the live toggle.

The mechanism is the same `#if AURIS_DEV_TOOLS` used everywhere else and needs nothing new (§3.8.1, "a definition is the write path, not the value"): the value is read live by `ActiveConsoleSessionAuthorizer` in every build, and only the *definition* — the `get-setting`/`set-setting` path — is dev-only. What makes it a boundary rather than a speed bump is `settings.json`'s existing ACL (§10.5): admin-write-only, so with no pipe path there is no path at all for a normal user.

This is the deployment-configuration property (§3.8.1's second tier: admin edits a file, takes effect on restart) obtained without moving the setting into `appsettings.json` and without a second source of truth. The one wrinkle, dev-only and minor: `reset-setting` in a dev build restores the record default of `true`, not the installed value.

A second consequence, smaller: a normal installation cannot *see* the setting either, since `get-setting` is built from the same definitions. The log still records every rejection with its reason (`"client session N is not the active console session M"`), which is the diagnostic that actually matters.

### 10.3 Debug Bridge Hardening

Compile-time exclusion is the primary control, and as of 2026-09-21 it is narrower than it was: `AURIS_DEBUG_BRIDGE` is defined for the `Debug` configuration alone, so neither release variant contains the bridge (§18.3, §15.2). In `Debug` builds, the debug pipe's ACL is additionally restricted to the same user account that started the service, so another local account on a shared dev machine cannot inject fake Pod frames into someone else's debug session.

### 10.4 Input Validation and Fault Isolation

- Command parser: bounded line length; a parsing/execution fault stays scoped to the originating UI Pipe Session (structured `try`/`finally` ensures cleanup and deregistration from UI Pipe Registry regardless of outcome) and never propagates to the rest of the service. **No dedicated supervisor (decided 2026-10-01):** structured cleanup covers every exit — expected disconnect errors end a session quietly, anything else is logged, a `finally` always unregisters it, a client that stops reading is cut off by its bounded queue (§3.10), and an abrupt disconnect releases its trace subscriptions (§20.4). A session holds nothing worth restarting, since a client simply reconnects. The one remaining case, a reply that never comes, blocks only the session waiting for it, and its cause would lie in the component that failed to reply, which a supervisor would hide rather than fix. Evidence: on the installed Service, sessions killed mid-stream while tracing and many one-shot sessions beside a long-lived one left no trace in the log and no effect on later sessions. Reopen if a fault in one session is ever seen to reach another or the service.
- USB/debug frame parsing: validate frame length and `protocol_version` before trusting content. A malformed frame from a given Pod is a soft error scoped to that Pod's PodLink — it results in disconnection or a "warning" state (§6.2) for that Pod only, never a crash affecting other Pods or the service as a whole.

### 10.5 Persistence and Log File Protection

`%ProgramData%\Auris` ACLs are differentiated by subfolder/file:
- Configuration/state (`state.json`) and service settings (`settings.json`, §3.8): write restricted to the service account and Administrators; regular interactive users get no write access, preventing config tampering that bypasses the pipe's own authorization entirely.
- Logs (`logs\`): read granted to regular interactive users (so Auris Nexus, running unprivileged, can read them directly — §11), write restricted to the service.
- Firmware staging (`firmware\`, added 2026-10-03, §23): the inverse of `logs\`. Interactive users may create files and change only their own (CREATOR OWNER), so Auris Nexus can stage an image and one user cannot replace another's; the service account only reads. Provisioned by Auris Setup (`src/Auris.Setup/provision.ps1`, `Initialize-FirmwareStaging`). Nothing in it outlives its update: Nexus deletes what it staged once `update-firmware` answers — Service reads the whole image at that moment — and Setup empties the folder on install and uninstall (`src/Auris.Nexus/CLAUDE.md` §11.3).

### 10.6 Accepted Residual Risk

USB serial-number spoofing (a custom device presenting an already-known serial) requires physical access to the machine to plug in a device — treated as out of scope for v1; an attacker with physical USB access already has bigger problems to exploit than this.

~~An interactive user may disable `require-active-console-session`~~ — **closed the same day it was written (2026-09-21)**: the setting is baked at install time and a normal release has no pipe path to it (§10.2). A machine installed multi-user is one whose owner chose that, not one a logged-in user quietly relaxed.

### 10.7 Service Account

Auris Service runs with **least privilege, never as an administrator or LocalSystem**, unless a feature is proven to need more — in which case that is revisited explicitly, not assumed. The chosen identity is a **virtual service account**, `NT SERVICE\AurisService`: no password to manage, and a per-service SID that the installer can grant exactly the access it needs.

What each feature needs under that account:
- **Named pipe server** (§10.1): nothing beyond what a service account already has. The caller impersonation this line used to require `SeImpersonatePrivilege` for is gone (§10.2).
- **`%ProgramData%\Auris`**: the installer creates it and grants write access to the service SID (§10.5).
- **Windows Event Log** (§11): the event source is registered once at install time; writing afterwards needs no elevation.
- **WinUSB device access**: **verified 2026-09-22** under `NT SERVICE\AurisService`, installed by Auris Setup: discovery, session open, hot unplug/replug, and an operational pair after a restart (`src/Auris.Setup/CLAUDE.md` §11).
- **Core Audio endpoint volume/mute from a service**: enumeration and pairing to a capture endpoint **verified 2026-09-22** under `NT SERVICE\AurisService`; mute/volume writes and change notifications under that account still to confirm on the first Pod-driven change.

Installing/registering the service requires administrator rights once; running it does not.

## 11. Logging and Diagnostics

- **Interface**: `Microsoft.Extensions.Logging` (`ILogger<T>`), injected via DI into every macro-block — call sites stay agnostic of the concrete backend.
- **Backend**: Serilog — mature, standard in the .NET ecosystem, and supports both channels below through one call site routed by level/sink, with no custom routing code needed.
- **Two channels, different purposes, no overlap:**
  - **Windows Event Log** for significant, low-frequency, high-signal events (connection rejected, service start/stop, Pod transitioned to incompatible/warning). Natively queryable via `Get-WinEvent` from PowerShell — no custom query/filter code needed in Auris Service, consistent with reusing native tooling instead of building bespoke interfaces (§5).
  - **Rotating file logs** under `%ProgramData%\Auris\logs\` for verbose diagnostic tracing (every command, internal state transitions) — too high-volume for Event Log. Opened with explicit file-sharing (`FileShare.Read`/`ReadWrite`) so Auris Nexus (or any tool) can read/tail the file directly while the service keeps writing to it — avoids needing a "read logs" command on the pipe protocol entirely (§10.5 for the ACL that makes this possible for an unprivileged reader).
- Deliberately **no log-query command in the command surface** — logs are diagnostic data, not device state, and native tools (`Get-WinEvent`, `Get-Content -Tail`, `Select-String`) already do this well; adding a bespoke query/filter/pagination layer would be scope creep. The AurisPair trace stream (§20) is not an exception to this and does not touch either channel — see §20.7 for why, and for why mirroring Serilog into the pipe was rejected.
- Rotation/retention thresholds and both channels' verbosity are runtime settings (`log-verbosity`, `log-retention-days`, `log-max-file-size-mb`, `event-log-verbosity` — §3.8.1). A user sees only the first two; the other two are developer settings shown under the same Logging heading with developer styling.
- **Nothing silently stops the log (2026-09-23).** The file sink rolls at its size limit instead of stopping; retention is by age with the count limit disabled; Serilog's own failures (a file it cannot open or write — normally reported nowhere) go to `logs\serilog-selflog.txt` (`SerilogSelfLog`); unhandled exceptions on any thread and unobserved task exceptions are logged, a failed start is logged at Fatal, and the pipeline is flushed on every way out (`Program.cs`). `LogPipelineTests` covers the roll and the age-based retention.
- **Implemented (2026-09-14), `LogFileSinkBinder`.** Service never creates or manages the Event Log source (`manageEventSource: false` on the Serilog sink) — only Auris Setup does that, at install time (§10.7). Before adding the sink, Service checks whether the source is already registered; if not, the Event Log sink is skipped for that run — no exception, no startup failure, just one informational line to the file sink noting it's disabled — since an unregistered source is the expected state before install, not a fault. The check reads `HKLM\SYSTEM\CurrentControlSet\Services\EventLog\Application\<source>` directly rather than calling `EventLog.SourceExists`: that API enumerates every log on the machine and throws `SecurityException` if any one of them (e.g. Security) isn't readable under the caller's account, which the least-privilege virtual service account (§10.7) is not — the registry key for one specific, standard log has no such problem. Any failure to read that key (permissions, a locked-down environment) is likewise treated as "not registered," never surfaced as a startup fault. **Only a real Windows service writes to the Event Log (2026-09-29)**: a Service run from a console — a Development one beside an installed release (§7 step 0) — skips the sink, since the source is the installed service's name and its entries would be indistinguishable from the installed one's; `health` then reports the sink as not registered.

## 12. Naming Notes

Internal class names avoid clashing with the official ecosystem component name **Auris Pod** (root §4.6) and with common BCL/third-party type names. Full naming pass completed this session — all names below are confirmed, not provisional:
- `PodLink` — per-device live session.
- `AudioLink` — per-endpoint live session.
- `AurisPair` — the Pod/Audio relationship object; explicitly **not** `Pair`, to avoid collision with the many `Pair`-named types already common in .NET/BCL/third-party code.
- `UI Pipe Session` — the per-connected-client transport object; explicitly **not** `Connection Session`.
- `UI Pipe Registry` — the registry/broadcaster of active UI Pipe Sessions; explicitly **not** `Connections Registry`.
- `Virtual Pod` — the debug-bridge companion tool under `tools/debug/`; explicitly **not** "Fake Pod."
- `Orchestrator`, `Device Registry`, `Pairing Manager`, `Association Arbiter`, `Command Router`, `Event Publisher`, `USB Watcher`, `Audio Watcher`, `Persistence Manager`, `Settings Manager`, `Pipe Listener`, `Command Parser`, `IPodTransport`/`WinUsbPodTransport`/`DebugPipePodTransport`, `IPodDiscoverySource`/`UsbPodDiscovery`/`DebugPipePodDiscovery` — all confirmed as-is.

Windows service registration: service name **`AurisService`** (no spaces — it is also the virtual account name, §10.7), display name **"Auris Service"**.

`ChangeStart`/`ChangeEnd` (§3.6, §16.3) — finalized wire-protocol names, chosen specifically because they're neutral to both interaction shape (a continuous drag vs. a discrete tap) and to *why* Service wants them (echo suppression is a Service-side mechanism the Pod doesn't need to know about). Settled jointly with `tools/protocol-gen/` schema work; still to be mirrored into Auris Pod's own doc once it exists.

## 13. Corrections Made to the Root Document

This session found and fixed a real ambiguity in the root `CLAUDE.md`, recorded here for traceability:
- §4.3 and §5.2 previously implied a separate CLI executable/module distinct from "the pipe." Both were corrected: there is exactly one named pipe, used identically (same transport, same protocol) by manual/scriptable access and by Auris Nexus — never two mechanisms.

## 14. Open Items

Carried forward because the brainstorming session was deliberately frozen before reaching them. Items since decided were removed from this list and their decision written into the owning section: endpoint exclusivity (§3.1), output-mode selection and parser (§5), settings catalog and per-setting elevation (§3.8.1), log rotation/retention (§11), single-instance enforcement (§7 step 0), service account (§10.7), the Pod control-channel protocol v1 — handshake initiation, message catalog, frame format, change brackets, audio identity, service-down detection (§16) — `state.json` schema versioning (§3.7), audio-endpoint persisted identity, including sibling endpoints, same-name devices, renames and replacement units (§17), the release-variant build mechanism and the removal of elevation altogether (§18.3, §10.2), and per-Pod tunable overrides (§19). Decided-but-unimplemented work is tracked in §15.6.

- ~~The firmware-side "a `StateSync` must never itself trigger an outgoing Pod event" contract (§3.6) needs to actually be written down in Auris Pod's own doc once it exists~~ — **done**: `src/Auris.Pod/CLAUDE.md` §2.7, and hardware-confirmed 2026-09-19 (the Pod answered ~20 unsolicited `StateSync` messages with nothing).
- ~~**A Dev-Release of Auris Service, and calibration settings only it exposes**~~ — **decided and built 2026-09-21, now owned by §18, §18.3 and §19**: three build configurations with two independent compile gates, dangerous commands present only where `AURIS_DEV_TOOLS` is, elevation removed outright rather than merely displaced (§10.2), and per-Pod overrides saved, validated and reported (everything but delivery, §19.2). What remains open is the Dev Installer and Nexus's own Dev-Release, both listed in §18.3. The original entry is kept below for its reasoning, which §18 does not restate.

  Low-level calibrations — `change-timeout-ms` and the Pod's resync wait as one paired setting (§16.6), and anything similar that follows — are to be fine-tuned by the developer and then fixed, not offered to ordinary users. The shape proposed: a separate Dev build of Service, paired with a Dev build of Nexus, which exposes these over the ordinary pipe; the normal release simply does not carry them. Service would then communicate its chosen figure to the Pod by its own means, with the Pod holding an opaque number and none of the reasoning (`src/Auris.Pod/CLAUDE.md` §9).

  Shape of the flow, as far as it is decided: Nexus presents the settings and an explicit **Save** that sends the whole set to Service over the pipe; Service persists its own half and forwards the whole set to the Pod over Bulk (§16.6). ~~Service-owned calibrations are re-sent each session rather than persisted on the device~~ — **this clause is the source of a misreading and is corrected in §18.2**: the Pod owns its defaults and normally runs on them with nothing sent; only a saved per-Pod override travels, and only when one exists. What was right in it is where an override lives: on the PC, never on the device, so a Pod moved to another machine arrives carrying none of the previous one's tuning (`src/Auris.Pod/CLAUDE.md` §9.1).

  Bundled with it, the same direction reconsiders **what elevation is actually for** (§5.2, §10): elevation should gate things that affect the OS, not tuning of a device the Service itself owns — so a Dev build is a better boundary for these than the privileged-command gate, and Nexus may not need elevation for them at all. ~~That is a real change to §4.3's elevation story and wants deciding deliberately rather than drifting into.~~ **Decided 2026-09-21, and further than this entry anticipated**: the user's position is that elevation should mean "affects critical areas of the OS" and that Auris Service has none, so elevation is not narrowed but removed entirely (§10.2).
- ~~**Recovering a Pod that wrongly concluded Service is gone**~~ — **closed 2026-09-30, by the user, not by Service.** Nothing on this side can tell the state apart from a healthy idle Pod without polling, but the user can: the Pod says "no service" while Auris Nexus says connected. So recovery is a request — `reconnect-pod` (§15.4's table), offered by Nexus beside the Pod's status — which re-sends `HandshakeRequest` on the attached transport. The "wrong moment" cost below is accepted because a person asked for it while not touching the Pod. Built with a race found by its own test: the session must report `handshaking` *before* queueing the request, or a quick Pod's answer is overwritten and the session sticks in `handshaking` (`PodLink.RestartHandshake`, `ReconnectPodTests`). An automatic trigger, and a Pod-side "tap to reconnect" that would ask for this from where the user actually looks, remain possible later; the second needs a protocol message. Original entry: (found 2026-09-21 by cross-reading both sides; deferred by the user the same day — "a later job", to be attempted in Service if a good mechanism exists). The Pod leaves `SERVICE_UNAVAILABLE` only on a fresh `HandshakeRequest` (`src/Auris.Pod/CLAUDE.md` §2.7), and Service sends exactly one per transport session (§16.2). So a Pod that false-positives goes quiet **permanently** while Service sees a healthy link and never re-introduces itself; only a replug or a Service restart clears it. No trigger has been constructed — it needs a frame uncompleted for the Pod's 1000 ms stall window, and `PodLink`'s read loop never blocks (it decodes and posts to a channel, nothing more) — so this is "no known trigger, and no recovery either", not an observed defect. The candidate fix is Service-side and cheap in principle: re-send `HandshakeRequest` on a live transport that has gone silent past some bound. What makes it a decision rather than a patch is that the Pod treats every `HandshakeRequest` as a session boundary that resets `flags`/`flags_known` and swallows any open bracket (`src/Auris.Pod/CLAUDE.md` §2.7), so a probe sent at the wrong moment is not free — and "has gone silent" must not be measured in a way that amounts to the polling root §4.1 forbids.
- ~~Backpressure/overflow policy for an individual AurisPair's mailbox~~ — **decided 2026-10-01** (§4, "Backpressure"): consecutive queued volume values coalesce to the newest; nothing is dropped.
- ~~Whether a dedicated connection-fault supervisor is needed beyond structured `try`/`finally` cleanup~~ — **closed 2026-10-01: not needed** (§10.4, with the evidence and what would reopen it).
- ~~Whether WinUSB device access and Core Audio endpoint volume/mute actually work under the virtual service account (§10.7)~~ — **answered yes, 2026-09-22**, on the first install by Auris Setup: the Pod discovered, paired, unplugged/replugged and restored after a restart, audio endpoints enumerated, and the user reports Pod-driven mute/volume working (`src/Auris.Setup/CLAUDE.md` §11). The account choice stands.
- Audio bundles — one Pod driving several mirrored cards (§3.13): future feature, not planned; its policy questions are listed there.
- Selective per-property echo suppression using Core Audio's `EventContext` GUID (§3.14): future feature, not planned; blocked on a wire-protocol `Kind` field for change brackets that doesn't exist yet.
- Service self-update/deployment story (distinct from the Pod firmware update flow, which the root document already defers — root §9) — owned by **Auris Setup** (root §3/§6): install, upgrade, repair and uninstall are designed and built (`src/Auris.Setup/CLAUDE.md` §4–§11); the `state.json` major-migration flow is still undesigned (`src/Auris.Setup/CLAUDE.md` §10).
- Whether Virtual Pod grows a GUI (slider/mute mirroring the Pod's on-device controls) for real-time interactive testing, beyond its initial console form (§9).
- Whether/how the debug bridge should mirror the reserved Bulk data channel (root §5.3) — paused mid-discussion, see docs/clipboard/debug-bridge-virtual-pod.md.
- ~~Whether it's worth also watching `settings.json` for out-of-band manual edits (`FileSystemWatcher`)~~ — **closed 2026-10-01: no**; a hand edit is an admin act applied on restart, with the rule to stop the Service first (§3.8).
- ~~**Whether the trace stream (§20) also carries commands arriving from *other* pipe sessions.**~~ — **closed 2026-09-21: yes, from every session, with no session named.** Half of it turned out to exist already: commands addressed to a pair (`set-volume`, `set-mute`, `toggle-mute`, `force-resync`) were traced from the start. What was added is the rest — commands that reach a pair indirectly, and a pair command refused because the pair was not operational. §20.1 has the list. No session is identified, so this stays consistent with the no-originator decision below: it says *what* caused an effect, never *who*.
- ~~**Which of §21's proposals are actually built, and in which release variant**~~ — **closed 2026-09-21: all of them were built the same day.** `list-rejected` and `re-enumerate` went into the normal release; `drop-pod`, `save-now`, `reload-state` and `trace` are dev-only; `retry-pair` was dropped as redundant with `re-enumerate --audio`. What is now owed is test coverage, tracked in §15.6.
- ~~**A monotonic sequence number on state events.**~~ — **closed 2026-09-21: not adopted.** A client dropped by UI Pipe Registry for being slow cannot detect the gap from inside the stream; the disconnect is the signal. That is enough, because every state event payload is a full idempotent snapshot rather than a delta: a client upserts and the last value wins, so the recovery from any gap is one reconnect plus one full re-read — which a client must do after every reconnect anyway. A sequence number would only detect a gap whose remedy is already mandatory. **Reopen if state events ever become deltas**, where a gap would be a correctness problem rather than a staleness one; it is a wire change once Auris Nexus ships. The §20 trace stream carries `seq` for its own reasons and does not bear on this.
- ~~**Whether §20.3's "explicit `bracket: null`" should hold on the wire**~~ — **closed 2026-09-21: no.** The text was corrected to match the wire: an absent `bracket` means atomic, the same "absent means null" rule every other nullable field on the pipe already follows. Always writing the key, or adding an explicit `atomic` marker, were considered and not taken.
- **Runtime failure detection for discovery sources, and then a `source-health-changed` event** (§21). A source's health is recorded only at startup and on a `re-enumerate` retry; nothing notices a source that dies while running, so `health`'s `started: true` means *started*, not *still alive*. An event built on today's record would almost never fire and would be silent in the one case that justifies it — so the event waits on detection. Detection must come from error signals already on the path (a failed callback registration, a COM error from Core Audio, a failed re-arm), never from polling (root §4.1). **Partly built 2026-10-01**: the `state` field, the event, and death detection for the debug bridge and WinUSB (§21). A measurement the same day showed a Windows Audio restart does not kill Core Audio discovery — notifications and the enumerator survive, and Windows itself reports every endpoint leaving and returning — so the planned automatic recovery and the "false departure" fix were dropped. Restarting **AudioEndpointBuilder**, measured the same way, behaves identically, so Core Audio needs no death detection at all. Auris Nexus shows a source that is not running as a notification (`src/Auris.Nexus/CLAUDE.md` §5.9). **Done.** Plan and measurements were in a clipboard note, deleted once done: `git show e5b02cd:docs/clipboard/discovery-source-health.md`.

**Decided, not open, and recorded here because it was asked and answered (2026-09-21): events carry no originator.** A client cannot tell whether an event was caused by its own command, by another session, by a Pod touch or by the Windows mixer, and the originating session receives its own echo like everyone else. This is deliberate. §3.6's "the final resync reflects the true merged outcome regardless of who caused it" is the same principle on the Pod side: broadcasting one authoritative snapshot to everyone is what keeps clients from diverging, and an origin field would invite a client to filter its own echo and then trust its local optimistic state instead — the staleness this design exists to prevent. Nothing is exposed that would make attribution possible anyway: a UI Pipe Session's id is never disclosed to the client. If it is ever wanted, the missing plumbing is a client-visible session id, an `origin` field on `PipeEvent`, and a caller threaded from the command through Event Publisher into the broadcast.

**Pod firmware update** (decided 2026-10-03, not built): its open items are listed in §23.7.

Some of the items above have a **provisional** implementation in the scaffold — see §15.3. Provisional means "chosen so the code compiles and the flows can be tested, isolated so it is cheap to change"; it does not close the item.

## 15. Implementation Scaffold

The architecture in §2–§11 is implemented as a compiling, tested skeleton. Pod management is real code end to end: the v1 control-channel protocol (§16), the PodLink session and state model (§6.2/§6.6), the WinUSB backend (§3.2 — unit-tested through its native seams and **verified end to end against a real Pod on 2026-09-22**, §22) and the debug bridge with Virtual Pod (§9). Audio is real code end to end too: the Core Audio backend (§3.3, §3.5 — **verified against real endpoints**, not yet under the service account) and the GUID-keyed audio identity model with its match cascade (§17). Simulated Pods and audio endpoints remain for automated tests and hardware-free runs.

### 15.1 Layout

| Path | Contents |
|---|---|
| `Auris.slnx`, `Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props` (repo root) | Solution (its three `BuildType`s, §18.3); shared build settings (nullable warnings as errors, the `Configurations` list); the `AURIS_DEBUG_BRIDGE` and `AURIS_DEV_TOOLS` compile gates and Dev-Release's release semantics (§15.2); central package versions |
| `src/Auris.Contracts/Protocol/` | v1 control-channel types matching §16.1 — **generated** by `tools/protocol-gen/` (root §5.4) from `tools/protocol-gen/schema/control_protocol.yaml` into `ControlMessages.g.cs` — the hand-written `ControlFrame` codec, `IControlMessage` marker interface, and `PodIdentityPolicy` (the shared VID/PID/serial check of §9, real values since 2026-09-17) |
| `src/Auris.Contracts/DebugBridge/` | Debug pipe name derivation and the preamble codec (§9) — shared by Service and Virtual Pod, not part of the control-channel catalog |
| `src/Auris.Contracts/Pipe/` | Pipe envelopes (`request`/`response`/`event`), status enums, DTOs, event names, shared JSON options |
| `src/Auris.Service/Orchestration/` | Orchestrator (§3.1), its mailbox and messages, Device Registry, Pairing Manager, Association Arbiter, Command Router, Event Publisher |
| `src/Auris.Service/Pods/` | `IPodTransport`, `IPodDiscoverySource`, `PodLink` (§3.4), compatibility policy (root §5.6), `PodTunables` and their catalog (§19) |
| `src/Auris.Service/Audio/` | Endpoint abstractions, `AudioLink` (§3.5), the composite endpoint provider, and the pure identity logic of §17 — tier keys and heuristics, hardware-lineage selection, match cascade (`AudioIdentity.cs`) |
| `src/Auris.Service/Pairing/` | `AurisPair` with echo suppression (§3.6) and `AudioName` (§16.4) |
| `src/Auris.Service/Discovery/` | Pod/Audio Watchers as `BackgroundService`s (§3.2, §3.3) |
| `src/Auris.Service/Discovery/CoreAudio/` | `CoreAudioBackend` (pure logic: discovery source + endpoint provider) over one native seam, `ICoreAudioSystem`, implemented by `WindowsCoreAudioSystem` (MMDevice API, property store, Configuration Manager lineage walk) and `CoreAudioEndpointControl` (`IAudioEndpointVolume` + callback) |
| `src/Auris.Service/Discovery/Usb/` | `UsbPodDiscovery` (pure logic) over two native seams — `CmDeviceInterfaceMonitor` (`CM_Register_Notification`) and `WinUsbPodDeviceOpener` (descriptor read) — and `WinUsbPodTransport` (overlapped I/O on the thread-pool completion port, §4.2); `DeviceHandleNotification` (per-handle query-remove, §3.2); descriptor parsing |
| `src/Auris.Service/Discovery/DebugBridge/` | `DebugPipePodDiscovery`, `DebugPipePodTransport` (§9) — `#if AURIS_DEBUG_BRIDGE` only |
| `tools/debug/Auris.VirtualPod.Client/` | Debug-bridge client library (§9): connect + preamble, raw frame send/receive, frame formatter |
| `tools/debug/Auris.VirtualPod/` | Virtual Pod console REPL (§9.1) |
| `src/Auris.Service/Pipe/` | Pipe Listener, UI Pipe Session, UI Pipe Registry, the DACL and active-console-session check (§3.9–§3.11, §10.1) |
| `src/Auris.Service/Persistence/`, `Settings/` | `state.json` and `settings.json` owners (§3.7, §3.8) |
| `src/Auris.Service/Simulation/` | In-memory simulated Pods (speaking real encoded frames) and audio endpoints |
| `src/Auris.Service/Hosting/` | Options, paths, DI composition root (`AddAurisService`), Serilog level binding, `IShutdownCheckpoint`/`AurisServiceLifetime`/`ShutdownPhaseHints` (§8) |
| `tests/Auris.Service.Tests/` | Unit tests (parser, frame codec, descriptors, identity/preamble, audio identity cascade, `state.json` schema), flow tests running the full composition in-process, USB and Core Audio discovery tests with fake native seams, CM and Core Audio interop smoke tests against the machine's real devices, and debug-bridge flow tests driving the service with Virtual Pods over the real pipe |
| `tests/Auris.VirtualPod.Tests/` | Virtual Pod console command catalog and frame formatter |

### 15.2 Runtime Wiring Notes

- **Mailbox split from the Orchestrator.** `OrchestratorMailbox` owns the channel and implements `IOrchestratorInbox` (producers) and `ICommandDispatcher` (pipe sessions). This breaks the DI cycle Orchestrator → Registry → PodLink → Orchestrator.
- **Bootstrap (§7).** Watchers start their sources (live registration first, then enumeration) and post discoveries into the mailbox as they arrive. `BootstrapCoordinator` completes when both watchers have enumerated and persistence has loaded; the Orchestrator then applies persisted state, rebuilds pairs and pushes availability in one message. Commands arriving earlier get `initializing` (only `status`/`help` are served).
- **Hosted-service order** is significant: Settings → Pipe Listener → Pod Watcher → Audio Watcher → Orchestrator. The host stops them in reverse, so the Orchestrator drains, tears down, flushes and broadcasts `service-stopping` before the Pipe Listener closes sessions (§8).
- **PodLink survives reconnects**: one per registry entry, with a transport attached per physical session; stale session reports are discarded by session ID. An `AurisPair` exists for as long as its association does and is *suspended* (via availability updates) rather than destroyed when a side disappears.
- **`ResyncRequest` (§16.6)** reaches `AurisPair` as a `PodInputKind` like any other inbound Pod event, and is answered with a forced `StateSync` before the operational gate — so a suspended pair answers with its flags-only sync rather than staying silent.
- **Echo suppression (§3.6)** uses a single `TimeProvider` timer re-armed on every change packet; a timeout message is honored only if the elapsed time since the last packet really exceeds the timeout, so a stale timer firing is harmless. An endpoint change notification is treated as "something changed" only: the pair re-reads the settled value instead of trusting the payload, because Core Audio notifications are asynchronous and an intermediate value from earlier in a drag can arrive after `ChangeEnd`. Non-forced StateSyncs identical to the last one sent are skipped, which is what then absorbs those late echoes; forced syncs (activation, resync, reconnect) always go out.
- **PodLink sessions.** The handshake deadline is armed before `HandshakeRequest` is queued and comes from `IPodTransport.HandshakeTimeout`. Until a compatible `Handshake`, `PodLink.TrySend` refuses everything — the session itself sends only the pinned messages (`HandshakeRequest`, `HandshakeRejected`) — and touch input is dropped. Inbound, the read loop drops **every** frame but a `Handshake` until one has arrived, reporting nothing for it (§16.2), so a frame left over from a dead session cannot put a fresh one in `Warning`. A Pod whose version mismatches is told `HandshakeRejected` even if the rest of its `Handshake` has another layout (the version prefix is read on its own, §16.2); a matching version with the wrong length is a `Warning`. Detaching flushes already-queued frames (bounded, 1 s) before closing, which is how `ServiceStopping` reaches every compatible Pod at shutdown — pairs are disposed first so no StateSync can follow it.
- **Departures are identified by transport, not serial.** `OnPodDeparted(serial, transport)` detaches only if that transport is the attached one, so losing a rejected duplicate (same serial from a second source, or a reconnect racing the old session) never detaches the live Pod. A transport that closes on its own (`PodSessionState.Closed`) is treated as a departure too; a later report for it is a no-op.
- **Backends are chosen once in DI** (§9), independently: `Auris:Pod:UsbEnabled` (default on; the test host turns it off so tests never open a physical Pod), `Auris:Audio:CoreAudioEnabled` (default on; the test host turns it off so tests never touch the developer's real audio devices), `Auris:DebugBridge:Enabled` (honored only in `AURIS_DEBUG_BRIDGE` builds), and `Auris:Simulation:Enabled` (in-process simulated Pods and audio endpoints, which can run alongside real Core Audio: endpoint opens go through `CompositeAudioEndpointProvider`, which asks each backend in turn). `appsettings.Development.json` enables the debug bridge and real Core Audio with simulation off (its 3 simulated endpoints stay listed, ready to switch back on), a dev data directory under `%LOCALAPPDATA%\Auris\dev` and pipe `Auris.Service.Dev`.
- **Core Audio backend (§3.3, §3.5).** Same shape as USB discovery: `CoreAudioBackend` is plain logic over `ICoreAudioSystem` (registered with `TryAdd`, so tests replace only the native part). `IMMNotificationClient` callbacks only enqueue (they run on an RPC thread and must not block or call back into the MMDevice API); one loop re-reads the endpoint for every notification and reports what changed since last reported — arrival, departure, rename, or a metadata change as an idempotent re-arrival. Registration precedes enumeration, and only `DEVICE_STATE_ACTIVE` endpoints are ever reported. Rename relay rides `OnPropertyValueChanged`, filtered natively to the name properties (`PKEY_Device_FriendlyName`, `PKEY_Device_DeviceDesc`). COM runs in the MTA: every thread touching it is a thread-pool thread, so no explicit `CoInitializeEx` is needed. Core Audio calls stay synchronous inside a pair's mailbox: measured at ~0.06 ms per read and ~0.5 ms per write on the development machine, far below any interaction timescale (§4.2).
- **Hardware lineage.** The serial of §17.3 lives on an ancestor of the endpoint, not on the endpoint. `WindowsCoreAudioSystem` starts from the device of the kernel-streaming filter the endpoint is wired to — the interface path Device Topology already gives for the slot, resolved with `CM_Get_Device_Interface_Property(DEVPKEY_Device_InstanceId)` after dropping its `{n}.` prefix, and read back from the node for canonical casing — walks up with `CM_Get_Parent`, and reports the nearest node that is not a USB interface function (`…&MI_nn\…`): for a composite USB device, the device one level above the interface. Container ID comes from the endpoint's own property store (`PKEY_Device_ContainerId`), not from that hardware node, because the two can differ — an HDMI endpoint belongs to the monitor, its HD Audio function to the PC. **Why not the endpoint's own device node** (`SWD\MMDEVAPI\<endpoint-id>`), which was the source until 2026-10-01: Core Audio announces an arriving endpoint before that node exists — on a replug, and on a Sound-settings enable too, which recreates it — so every live arrival came without lineage and was recognized only by `AdapterName`. Found on hardware (the run's record: `git show 7e623a4:docs/clipboard/audio-live-hardware-tests.md`) and fixed the same day, confirmed by a replug and a Sound-settings disable/enable both resolving by `HardwareSerial`; the node remains the fallback, and `CoreAudioInteropSmokeTests.ArrivalSafeLineage_MatchesTheEndpointNodes` pins the two sources to the same answer for every endpoint present. Both values are reported raw; every judgment about them is Device Registry's (§17).
- **Endpoint failure.** Any COM failure on an opened endpoint becomes `AudioEndpointUnavailableException`. `AudioLink` then deactivates, and the pair suspends at once (Pod told audio is unavailable, command answered `conflict`) — as if the endpoint had departed. The registry-level departure is not assumed: the link asks the provider to re-verify, and the backend reports a departure only if the endpoint is really no longer active. An endpoint still present is left alone, since nothing would ever re-announce it; its pair retries activation at the next availability change (Pod reconnect, endpoint re-arrival or rename). Opening also re-verifies on failure, and never loops.
- **Audio identity reconciliation (§7 step 3, §17.2).** Every newly reported endpoint becomes an ephemeral entity first; `DeviceRegistry.Reconcile` then runs the pure `AudioIdentityMatcher.Resolve` over all present ephemeral entities against all absent persisted ones, after every arrival, every departure, and once persisted state is loaded at bootstrap. Each match is an absorption: the persisted entity takes over the binding and the observed snapshot, and the ephemeral ID is announced with `audio-removed` (clients may already have seen it), followed by `audio-changed` for the target and an availability refresh of its pair.
- **Slot and name halves.** `WindowsCoreAudioSystem` reads the slot through `IDeviceTopology` → `IConnector::GetDeviceIdConnectedTo` (filter interface path; the reference string after its class GUID) and `IConnector::GetConnectedTo` → `IPart::GetLocalId` (pin), and the name halves and form factor from the endpoint property store. A rename re-reports the endpoint through `OnEndpointArrived`; there is no separate rename path.
- **Three configurations, two independent compile gates** (§18.3), both in `Directory.Build.targets`, both overridable with `-p:AurisDebugBridge=…` / `-p:AurisDevTools=…`:
  - **`AURIS_DEBUG_BRIDGE`** — `Debug` only. The bridge is bring-up instrumentation, an alternate transport standing in for hardware, so neither release variant carries it.
  - **`AURIS_DEV_TOOLS`** — `Debug` and `Dev-Release`. The developer surface used against a *real* Pod: injection, `force-resync`, the per-Pod tunable commands (§19), and the `change-timeout-ms` setting definition.
  - Neither is derived from the other or from `!= Release`; `Debug` gets both only by being the superset.
  - `Dev-Release` also sets `Optimize`/`DebugType`/`DebugSymbols` explicitly, because the SDK recognises only the literal name `Release` as a release build and an unrecognised configuration silently inherits the unoptimised defaults. The two release variants differ in the code they include and in nothing else.
  - Test code is gated the same way, so each configuration simply runs a different number of tests (current counts are kept in one place only, §15.5, so they cannot drift here again; 32 Virtual Pod in every one — the Virtual Pod projects are dev tools in their own right and always build).
- **USB native seams.** `UsbPodDiscovery` depends on `IUsbDeviceInterfaceMonitor` and `IUsbPodDeviceOpener`, registered with `TryAdd` so tests replace just those two and run the real discovery logic inside the full composition. Arrivals and removals go through one serialized queue keyed by interface path (case-insensitive), which merges an enumeration snapshot with a live arrival and keeps removal after arrival. The identity is read from the device and serial-number string descriptors before any control-channel I/O; control pipes are the interface's first Interrupt IN/OUT pair, discovered rather than hard-coded.
- **Pipe buffers** are 64 KB so an event burst does not require the client to be mid-read; a session's final flush is bounded (2 s) so a non-reading client cannot pin shutdown or its own session.

### 15.3 Provisional Choices (each maps to an open item in §14)

Only choices still tied to an open §14 item, or filling a gap a decided section leaves unspecified, are listed here; choices since decided moved to their owning sections, and the code changes they require are in §15.6. Each is isolated so it is cheap to change, and each is **not agreed** — to be discussed (per the protocol-decisions rule, nothing here is presented as settled) — until it moves out of this table into its owning section. One entry (whether `AudioName` is also re-sent on rename) already made that move, straight into §16.4, once the user confirmed it the same day this table was written. A second — `SetVolume`/`SetMute` being a debug-injection pair rather than a narrower `StateSync` — left the table on 2026-09-21: its purpose is recorded in §16.1, and the commands that emit it, `inject-volume`/`inject-mute`, are built and Dev-only (§15.4, §18.1). The row had gone on calling them unbuilt after they shipped.

| Choice made | Where | Open question it stands in for |
|---|---|---|
| `AudioName.Alias` is UTF-8, truncated on a character boundary; `Flow` uses Core Audio `EDataFlow` values (Render 0, Capture 1) | `ControlMessages.g.cs` | §16.1/§16.4 give the widths, not the encodings; the Pod's font may argue for ASCII |
| A handshake timeout yields `Warning`; a late compatible `Handshake` still completes the session | `PodLink` | §16.2 says the Pod must leave `Handshaking`, not where to, nor whether it can recover |
| `Idle` also covers "present, paired, but the Pod is not live" | `DeviceRegistry.ToInfo` | §6.3's table has no row for that combination |
| `--endpoint` accepts either the Service audio ID or the raw endpoint ID of a present entity | `CommandRouter` | §5 fixes syntax, not this argument; the raw form is convenient from PowerShell and cannot collide with a GUID |
| A pair whose endpoint fails while still present stays suspended until its next availability change — no timed retry | `AurisPair` | Retry policy for a present-but-failing endpoint (e.g. access denied under the service account, §10.7) is unspecified; a timer would be a form of polling (root §4.1) |

### 15.4 Command Catalog

Per §5, this grows with each implemented command. Text mode: first line `OK[: message]` or `ERROR <status>: message`, record blocks of `key: value`, terminated by an empty line. JSON mode: one `response` envelope per request, `event` envelopes pushed at any time.

| Command | Target | Notes |
|---|---|---|
| `help [--verb <verb>]` | Router | Available while initializing. With no `--verb`, lists every command; with it, one command's declaration (synopsis and its option schema — name/required/type/choices/range, §5). There is no privilege field; it went with the elevation gate (§10.2, §18.3) |
| `status` | Router | Phase, versions, counts. Available while initializing |
| `health` | Router + Service Diagnostics | §21: per-discovery-source `state` (`running`/`failed-to-start`/`died`), `error` and `since-utc` (2026-10-01; replaced `started`, which meant *started*, not *alive*), whether the Event Log sink is actually registered (§11), and persistence facts — schema version on disk, whether `state.json` was quarantined at load, unsaved changes. Available while initializing, which is when a stuck bootstrap most needs explaining |
| `describe-environment` | Router | §21: build variant and the two compile gates (§18.3), pipe name, data/state/settings/logs paths, and whether USB, Core Audio, the debug bridge and simulation are live. Available while initializing |
| `list-rejected` | Router + Service Diagnostics | §21: USB devices seen and refused — `open-failed`, `in-use`, `not-a-pod`, `no-control-channel` — with first/last seen and a repeat count. Bounded to 64 entries, newest kept. Available while initializing. `in-use` (added 2026-09-23) is a device another process already holds: WinUSB is exclusive, so `CreateFile` answers `ERROR_ACCESS_DENIED` (or `ERROR_SHARING_VIOLATION`) and the serial is never read — which is why this surfaces here and not as a Pod's `status-detail`. In practice it is a Development Service (§7) meeting a Pod the installed Service owns; a Debug build's log line says so, others stay neutral (`Discovery/Usb/UsbOpenFailure.cs`). Nothing announces the holder letting go, so the device stays refused until `re-enumerate --pods` or a replug |
| `re-enumerate [--pods] [--audio]` | Router → Pod/Audio Watcher | §21: re-runs the root §5.5 pass; neither flag means both. Retries `StartAsync` on a source that failed to start, and stops then restarts one that died (2026-10-01). Reports `reenumerated`/`restarted`/`not-supported`/`failed` per source |
| `mode --output <text\|json>` | Session | Session-local, never reaches the Orchestrator |
| `exit` | Session | Closes the connection |
| `list-pods` / `list-audio` | Device Registry | Pod `status` uses the §6.2 names (`handshaking`, `orphaned`, `incompatible`, `paired`, `paired-audio-unavailable`, `warning`, `disconnected`) plus `protocol-version`, `firmware-version`, `paired-audio-id` and `status-detail` (§21: the reason behind `warning`/`incompatible`/`handshaking`, prose for a human and not something to branch on; null for the states that explain themselves); audio `status` is `idle`/`active`/`disconnected` (§6.3), with `id` (Service audio ID, §17.1), `endpoint-id` (raw, only while present), the names `friendly-name`/`endpoint-name`/`adapter-name`/`name` (Windows composed, Windows endpoint half, product half, Auris), and the identity snapshot `hardware-instance-id`, `container-id`, `slot`, `form-factor` |
| `pair --serial S --endpoint A` | Pairing Manager + Arbiter | `A` is the audio ID or a present endpoint's raw ID. Replaces a previous association of the Pod; persists |
| `unpair --serial S` | Pairing Manager | Pod returns to orphan; persists |
| `pair-status --serial S` | AurisPair | `audio-id`, `channel-state` (`operational`/`suspended`), `is-change-in-progress`, live volume/mute (§6.6), plus §21's `pod-live`, `audio-present` (the two halves behind a suspended channel) and `swallowing-stale-input` (§3.15) |
| `set-name (--serial S \| --endpoint A) --name N` | Device Registry | Empty name clears; persists (§6.1 trigger). Renaming a paired endpoint re-sends `AudioName` to a live Pod (§16.4); renaming a live Pod re-sends `PodName` (§16.7) |
| `forget --serial S` | Pairing Manager + Registry | Drops every saved attribute; absent Pod disappears |
| `reconnect-pod --serial S` | PodLink | §14 (2026-09-30): re-sends `HandshakeRequest` on the transport already attached, so a Pod that concluded Service was gone comes back without a replug. The session returns to `handshaking` and, on the Pod's answer, is live again with everything a new session is sent. Refused for a Pod not connected or already handshaking. Normal release — Auris Nexus offers it beside the Pod's status (`src/Auris.Nexus/CLAUDE.md` §5.3) |
| `update-firmware --serial S --path P --version X.Y.Z` | Firmware Update Manager | §23 (2026-10-03). Checks the staged UF2 first (§23.5) and refuses a bad one with the Pod untouched; then starts the update and answers at once with its first phase. From there it reports itself as `firmware-update-changed` events and through the Pod's `status`. Refused while an update already runs on that Pod. Normal release — Auris Nexus drives it (`src/Auris.Nexus/CLAUDE.md` §11) |
| `cancel-firmware-update --serial S` | Firmware Update Manager | Only while the update waits for the user (`waiting-for-loader`); once the loader is in use an update is not abandoned half way |
| `set-volume --serial S --level 0-100` | AurisPair | Requires an operational pair |
| `set-mute --serial S --state on\|off\|toggle` | AurisPair | Requires an operational pair |
| `get-setting [--key K]` / `set-setting --key K --value V` / `reset-setting --key K` | Settings Manager | Forwarded; `set-setting`/`reset-setting` broadcast `setting-changed` |

**Developer surface** — `#if AURIS_DEV_TOOLS`, so present in `Debug` and `Dev-Release` and absent from `Release` entirely (§18.1). A normal release does not refuse these, it does not have them: `help` cannot name one and the router answers `unknown-command`.

| Command | Target | Notes |
|---|---|---|
| `force-resync --serial S` | AurisPair | Sends an authoritative StateSync. Was the one `Privileged` command; that flag no longer exists (§10.2) |
| `inject-volume --serial S --level 0-100` | PodLink | §16.1 injection: tells the Pod to act as though the user had done this. Goes straight to the link, not through the pair — the Pod's own replayed `ChangeStart`→`VolumeChanged`→`ChangeEnd` comes back up the normal input path and is what actuates anything. Needs a live session, not a pairing. On a paired Pod it leaves a command note in the trace ahead of that bracket (§20.1), the only thing that tells it apart from a real finger |
| `inject-mute --serial S --state on\|off` | PodLink | As above. No `toggle`: the wire message carries an explicit state (§16.1) |
| `get-pod-tunable --serial S [--key K]` | Device Registry | §19. Reports the saved value (null when there is none — the normal case), the Pod's own default, the range, and `delivered` |
| `set-pod-tunable --serial S --key K --value <ms>` | Device Registry | Saves an override for that Pod; persists (§6.1 trigger). Rejects out of range rather than clamping |
| `reset-pod-tunable --serial S [--key K]` | Device Registry | Clears one override, or every one for that Pod when `--key` is omitted |
| `drop-pod --serial S` | Router → Orchestrator | §21: the detach a departure would have caused. Nothing reconnects it by itself; `re-enumerate` brings a still-present USB Pod back. Not `forget`, which clears saved attributes and leaves the session live |
| `enter-loader --serial S` | PodLink | §23: sends `EnterLoader`, leaving the Pod in its loader with no update running (`in-loader`). For trying the paths an update takes from there |
| `inspect-loader --serial S` | Firmware Update Manager | §23: opens the Pod's loader and reports the partition booted last and the slot an update would write, writing nothing. Its USB reads run inside the Orchestrator's loop, acceptable for a dev diagnostic and nothing a normal command does |
| `save-now` | Router | §21: forces a write even when nothing is dirty |
| `reload-state` | Router → Orchestrator | §21: re-reads `state.json` and reconciles as bootstrap does — every runtime pair is destroyed and rebuilt |
| `trace (--serial S \| --all) [--level off\|semantic\|frames]` | Router + Trace Subscriptions | §20. Scoped to the connection it arrives on; `--all` covers pairs created later; a serial that is not paired yet is accepted and starts producing once the pair exists. No `--level` means `semantic`. Production per pair is the maximum any session asks; delivery is filtered per session, so a `semantic` subscriber is never handed raw frames because another session asked for them |

Events: `service-status-changed`, `service-stopping`, `pod-changed`, `pod-removed`, `audio-changed`, `audio-removed`, `setting-changed`, `pair-changed` (§21 — pair state used to be readable only by asking, which made a client poll for the one thing root §4.1 forbids polling for), `source-health-changed` (§21, 2026-10-01 — one discovery source's `DiscoverySourceInfo` whenever its state changes), `firmware-update-changed` (§23, 2026-10-03 — a `FirmwareUpdateInfo`: serial, phase, version, percent while writing and verifying, error when failed; the last one of an update is `done`, `failed` or `cancelled`). Dev builds add `trace-frame`, `trace-summary` and `trace-dropped` (§20), delivered only to a subscribed session. `pod-changed` is sent only when the Pod's snapshot differs from the last one sent for it (since 2026-09-30, §22.2 finding 3).

**Text mode renders a nested record, or a list of records, as an indented block** rather than through `ToString()` — the §21 diagnostics DTOs are the first to nest, and the compiler-generated `Type { A = 1 }` form would have lost the `key: value` format entirely. A list of scalars still renders inline. `--output json` is unaffected.

Manual use from PowerShell (dev pipe name shown):

```powershell
$p = [System.IO.Pipes.NamedPipeClientStream]::new('.', 'Auris.Service.Dev', 'InOut'); $p.Connect(3000)
$w = [System.IO.StreamWriter]::new($p); $w.AutoFlush = $true; $r = [System.IO.StreamReader]::new($p)
$w.WriteLine('list-pods'); while (($l = $r.ReadLine()) -ne '') { $l }
```

### 15.5 Build, Run, Test

- `dotnet build Auris.slnx` — must stay at 0 warnings.
- `dotnet test Auris.slnx` — flow tests run the real composition in-process (unique pipe name, temp data directory, simulated backends) and await state through events and simulated devices rather than sleeping.
- `dotnet run --project src/Auris.Service` — Development environment: debug bridge on, real Core Audio, console + file logging. A development data directory still holding a schema-1 `state.json` makes the service refuse to start (§3.7); delete that file.
- The Core Audio smoke tests (`CoreAudioInteropSmokeTests`) run against the machine's real endpoints and never change them. The single write test is skipped unless `AURIS_CORE_AUDIO_WRITE_TESTS=1`; it moves one capture endpoint's volume by 1% and restores it. Run them with `--logger "console;verbosity=detailed"` to see each endpoint's lineage and which identity tiers it can use.
- `dotnet run --project tools/debug/Auris.VirtualPod -- --serial VPOD-1` — one Virtual Pod against the dev service (`--pipe <command pipe>` for another instance, `--vid`/`--pid` to impersonate a non-Auris device). Type `help`; nothing is sent unless typed, including the `Handshake` reply (`Handshake 2 0.1.0`).
- **Three configurations** (§18.3). `dotnet build -c Release` — neither the debug bridge nor the dev surface in the binary. `dotnet build -c Dev-Release` — a release build with the dev surface but no bridge. `dotnet test -c <config>` runs whatever that configuration compiled: 337 / 327 / 286 Service tests for Debug / Dev-Release / Release as of 2026-10-01, plus 32 Virtual Pod tests in each, at zero warnings. The one added on 2026-09-22 is `CoreAudioInteropSmokeTests.ForeignEndpointId_CannotBeOpened_AndSaysSoInsteadOfThrowingSomethingElse`: with simulation running beside real Core Audio, opening a simulated endpoint through the Core Audio backend threw an `ArgumentException` (E_INVALIDARG) that `WindowsCoreAudioSystem.Open` did not catch, and the pair stayed suspended with both sides present — found by Auris Nexus's first run against a Development Service. §20 and §21 are covered by `TraceTests`, `DiagnosticsTests`, `DevDiagnosticsTests`, `UiPipeSessionTraceTests` and the §21 cases in `UsbPodDiscoveryTests`; disconnects mid-operation by `PodDisconnectRaceTests`; the WinUSB transport's orderings of completion, cancellation and close — a transfer completing after `CancelIoEx` during disposal included — by `WinUsbTransportRaceTests`, over the `IWinUsbPipes` seam (§3.2); a queued volume backlog collapsing to its newest value by `VolumeCoalescingTests`, which hold a simulated endpoint's writes the way a stalled Core Audio call would (§4).

### 15.6 Backlog: Decided, Not Yet Implemented

Where the scaffold still differs from a decision recorded in this document. Remove an entry in the same change that implements it.

| Decision | Scaffold today | Change needed |
|---|---|---|
| ~~Virtual service account (§10.7)~~ | **Done 2026-09-22** by Auris Setup: registration, account, `%ProgramData%\Auris` ACL, Event Log source, verified on the user's PC | `src/Auris.Setup/CLAUDE.md` §5, §11 |
| ~~Install-time bake of `require-active-console-session` (§10.2)~~ | **Done 2026-09-22**: Setup asks single-user / multi-user and writes `requireActiveConsoleSession` into `settings.json`, touching no other key; on upgrade the previous answer is kept (Repair) or pre-selected (Change) | `src/Auris.Setup/CLAUDE.md` §5 step 7 |
| Installer-owned schema migration (§3.7) | No installer exists yet. `state.json` is at `2.2` (2.0: audio identity, §17; 2.1, additive: slot, form factor and name halves in the snapshot; 2.2, additive: per-Pod tunable overrides, §19) and Service fails fast on any other major, including the flat `1` it replaced — which only ever existed in development data directories | Owned by **Auris Setup** (same component as the virtual-service-account row above); a 1→2 migration step only if a deployment on schema 1 turns out to exist |
| Delivery of a per-Pod tunable override (§19.2, §18.2) | Overrides are declared, validated, persisted and reported; nothing sends one. `PodTunableInfo.Delivered` is always false and `set-pod-tunable` says so in its reply | The Bulk data channel (root §5.3): the whole set, after the link is established and the initial `StateSync` has gone out. Unimplemented on both sides — see `src/Auris.Pod/CLAUDE.md` §9.2 |
| `STOP_PENDING` checkpoint hint values (§8) | Implemented and wired at every real shutdown-phase boundary, but every `ShutdownPhaseHints` constant is guessed from the code's own internal bounds — never measured against a real Pod or an installed service | Validate (and adjust) each hint once Auris Pod hardware and Auris Setup both exist — watch Event Viewer's System log for an overrun during a real stop, ideally with more than one Pod attached |

Also still to do (from earlier sections, not new decisions): a driver reinstall with a paired endpoint, the one live Core Audio check not run (2026-10-01: unplug, disable, rename, port move and service-account volume/mute passed on the installed Service; the one defect it found, live arrivals losing their lineage, is fixed — §15.2 "Hardware lineage"; record: `git show 7e623a4:docs/clipboard/audio-live-hardware-tests.md`), the residue of the WinUSB backend's hardware verification (done 2026-09-22, §22; what is left is §22.3 and docs/clipboard/winusb-backend.md), and what is left of §22.2's observability findings (1–4 fixed, 4 confirmed on hardware 2026-10-01; 5 is the Pod's). The WinUSB disconnect race once listed here — an overlapped transfer completing after `CancelIoEx` during `DisposeAsync` — is covered by `WinUsbTransportRaceTests` since 2026-10-01 (§3.2).

## 16. Pod Control-Channel Protocol (v1, decided)

Consolidates every decision made about the Service↔Pod wire protocol (root §5.3/§5.4/§5.6) that doesn't already have a natural home elsewhere in this document. Bilateral with Auris Pod's own doc (`src/Auris.Pod/CLAUDE.md` §2/§3) — kept mirrored there, not left implicit in firmware behavior alone. `Contracts/Protocol/ControlMessages.g.cs` (§15.1) implements this catalog exactly, generated from `tools/protocol-gen/schema/control_protocol.yaml` (root §5.4) since 2026-09-17; the encodings §16 leaves open are listed as provisional in §15.3.

### 16.1 Message Catalog and Frame Format

**One USB transfer carries one or more whole frames; a frame never spans two transfers** (decided 2026-09-18, bilateral — mirrored in `src/Auris.Pod/CLAUDE.md` §2.3, where the firmware-side reasoning lives). USB preserves transfer boundaries end to end and the largest frame below is 26 bytes against a 64-byte max packet, so a frame cannot be split; neither side buffers across transfers. Service sends exactly one frame per write today, and Pod tolerates coalescing anyway.

`FrameSize = 64` bytes (unchanged from the placeholder), but frames are **never zero-padded** — the actual USB transfer is always exactly `HeaderSize (1) + sizeof(payload)` bytes. USB interrupt transfers support short packets natively, so this costs nothing to do and is the real throughput lever during a rapid drag (§3.6); the *declared* max packet size mostly bounds MCU buffer footprint and host bandwidth reservation, both negligible for a single low-rate device on the RP2350's 520KB SRAM — so there was no benefit to shrinking it below 64, only headroom lost.

Message IDs are split by direction — Service→Pod uses `0x01–0x7F`, Pod→Service uses `0x81–0xFF` — and allocation is **append-only**: a retired ID is never reused.

**Corrected 2026-09-21**: this sentence previously said append-only was "enforced by the (not yet built, root §5.4) generator", which was wrong twice over. The generator *is* built (`tools/protocol-gen/generate.py`, and it is what produces both sides — §15.1), and it does **not** enforce append-only. What it validates is that every ID falls in its direction's range, and that no two messages share an ID or a name. Nothing records a *retired* ID, so nothing can notice one being reused; append-only is a convention today, held by whoever edits the schema. Adding a `retired:` list to the schema and a check against it is the obvious fix and is not yet done — cheap now, and cheaper than it will be once the catalog has outgrown the eight-plus-six it has. **Done 2026-09-30**: the schema has a `retired:` list (empty so far), and `generate.py` refuses a message that reuses a retired ID or name, and — the part that makes the list hard to forget — an ID the committed C# output still lists that has vanished from the schema without being retired (`tools/protocol-gen/README.md`). Append-only is now enforced, not a convention.

| ID | Message | Direction | Payload | Frame bytes |
|---|---|---|---|---|
| `0x01` | `HandshakeRequest` *(pinned, §16.2)* | S→P | — | 1 |
| `0x02` | `StateSync` | S→P | Volume:u16, Muted:u8, Flags:u8 | 5 |
| `0x03` | `SetVolume` | S→P | Volume:u16 | 3 |
| `0x04` | `SetMute` | S→P | Muted:u8 | 2 |
| `0x05` | `HandshakeRejected` *(pinned, §16.2)* | S→P | ExpectedProtocolVersion:u16 | 3 |
| `0x06` | `AudioName` | S→P | Flow:u8, Alias:24 bytes (null-padded) | 26 |
| `0x07` | `ServiceStopping` | S→P | — | 1 |
| `0x08` | `PodName` (§16.7, protocol 2) | S→P | Name:24 bytes (null-padded) | 25 |
| `0x09` | `EnterLoader` *(pinned, §23.1, protocol 3)* | S→P | — | 1 |
| `0x81` | `Handshake` *(pinned, §16.2)* | P→S | ProtocolVersion:u16, FirmwareVersion:3 bytes (Major.Minor.Patch, u8 each) | 6 |
| `0x82` | `VolumeChanged` | P→S | Volume:u16 | 3 |
| `0x83` | `MuteToggled` | P→S | Muted:u8 | 2 |
| `0x84` | `ChangeStart` (§3.6, §16.3) | P→S | — | 1 |
| `0x85` | `ChangeEnd` (§3.6, §16.3) | P→S | — | 1 |
| `0x86` | `ResyncRequest` (§16.6) | P→S | — | 1 |
| `0x87` | `EnterLoaderAck` *(pinned, §23.1, protocol 3)* | P→S | — | 1 |

No dedicated `Heartbeat` message exists — see §16.5 for why, and for how "Service is gone" is detected without one.

**`SetVolume`/`SetMute` are debug injection, not state** (clarified 2026-09-19; they were listed above from v1 with no stated purpose). They tell the Pod to behave *as though the user had just done this on its display*: the Pod replays each one through its own interaction path and answers with a full `ChangeStart` → `VolumeChanged`/`MuteToggled` → `ChangeEnd` bracket, and the value stays provisional until a `StateSync` confirms it, exactly like a real touch (root §5.1). They exist so Pod-originated behaviour can be driven before a real UI exists, and to reproduce it deterministically afterwards.

They are therefore **not** a narrower `StateSync` and must never be used as one: a change to the audio endpoint always reaches the Pod as a whole `StateSync` (§3.6, §6.5) and never as one of these. Because they make the Pod act as the user, they are **Dev-Release-only** — present in that build and absent from the normal one (§18.1, decided 2026-09-21, superseding the elevated/privileged command gate this paragraph previously named). Firmware implements the receiving side as of 2026-09-19 (`src/Auris.Pod/CLAUDE.md` §2.7), replaying each one through its real intent path; **the Service side is implemented as of 2026-09-21** — `inject-volume` / `inject-mute` (§15.4), inside `#if AURIS_DEV_TOOLS`. They write to the `PodLink` rather than to the pair on purpose: the frame is addressed to the Pod, and everything that follows is ordinary Pod-originated input, which is exactly the path they exist to exercise. A consequence worth stating: they work on an **unpaired** Pod too, where the Pod's own handling of input it has nowhere to send is itself worth driving.

### 16.2 Handshake, Compatibility, and Stability

**Initiation (decided)**: Service always initiates. It sends `HandshakeRequest` the instant it obtains a fresh transport for a Pod — whether from a live USB-arrival event or bootstrap enumeration (§7) — so the same code path covers both "Pod plugged in while Service runs" and "Pod already connected before Service started" (§3.4). The Pod never decides to (re-)handshake on its own initiative; it only ever answers. **One more occasion since 2026-09-30:** `reconnect-pod` (§14) sends it again on a transport already attached, at a user's request. The session is treated as fresh from that moment — not live, nothing but the pinned messages sent, anything the Pod still sends from before its answer dropped as pre-handshake — so the Pod comes back exactly as from a replug.

**Handshake timeout is a transport-level property, assigned by the factory, not one global value (decided).** `IPodTransport` exposes a `HandshakeTimeout` (`TimeSpan`), set by whichever discovery source constructs it: `UsbPodDiscovery` reads the real deployment-config `handshake timeout` (§3.8.1); `DebugPipePodDiscovery` uses its own, separately configurable default — finite but generous (~10 minutes) — long enough to type a `Handshake` reply by hand at the Virtual Pod REPL without pressure, but still bounded, so an abandoned session eventually leaves `Handshaking` (§6.2) rather than lingering forever with no way to clear it. `PodLink` just reads `transport.HandshakeTimeout` when arming its wait — it stays oblivious to *why* the number is what it is, the same way it's oblivious to everything else about which backend it's talking to (§9). Considered and rejected: a single global timeout (can't serve both real hardware and manual typing well at once); a separate `IHandshakeTimeoutPolicy` keyed by transport type (pure indirection — the constructing factory already knows which value to use for free).

**Serial identity lives outside Handshake (corrected).** The serial is a hardware-identity fact, not something that needs live round-tripped code to answer: for real hardware it comes from the USB descriptor, read by `USB Watcher` at discovery time (§3.2), before any handshake happens; for the debug bridge it comes from an equivalent pre-handshake preamble on the debug pipe (§9). Both backends know the serial and have already raised the discovery event *before* `HandshakeRequest` is ever sent. `Handshake` therefore does **not** carry `Serial` — doing so would create two sources of truth for a value Device Registry already keyed on. Its payload instead carries only what genuinely requires live running code to answer: `ProtocolVersion` and `FirmwareVersion` (below).

**Compatibility (root §5.6)**: exact `protocol_version` match required. On mismatch, Service replies `HandshakeRejected` carrying `ExpectedProtocolVersion` — the Pod compares that to its own known version to determine and display *which side* is out of date (`Expected > Mine` → Pod firmware needs updating; `Expected < Mine` → the PC-side app needs updating), without Service needing a separate reason code.

**Permanent stability rule** for `HandshakeRequest`, `Handshake`, and `HandshakeRejected` only (not the rest of the catalog, which stays free to evolve):
- Their message IDs are reserved forever — never renumbered or recycled, even across future protocol overhauls.
- Their fields are append-only and fixed-offset forever — `ProtocolVersion`/`ExpectedProtocolVersion` stays the first field at the first byte after the message-ID header in every future revision; anything new is appended after, never inserted or reordered.

This is what makes root §5.6's stated intent ("a future min/max version policy... without changing the wire format") actually achievable rather than aspirational: any future Service can always read the version field out of any past-or-future Pod's `Handshake`, even without understanding anything else added to it since.

**A session's first inbound frame is not guaranteed to be `Handshake` — Service discards anything that arrives before it (implemented 2026-09-21; hardware-confirmed on the Pod side 2026-09-19).** When the previous Service process dies without sending `ServiceStopping`, the device stays enumerated and one Pod→Service frame can already be handed to the endpoint hardware. The Pod cannot take it back: `auris_link_flush_tx` deliberately keeps the transfer already in flight, and TinyUSB's device stack has **no** abort API to cancel it (only open/close/xfer/stall — and closing the IN endpoint to force the issue would reset the data toggle, making the host silently discard the *next* packet as a retransmission, which is a far worse failure than the stale frame). So the moment a new Service opens the handle and posts a read, that orphan frame from the dead session completes first, ahead of the `Handshake`.

**Reproduced deliberately on hardware 2026-09-19**, after a first attempt destroyed the evidence (unplugging the Pod raises a bus reset, which clears the transport — so the orphan frame only survives a *process* death, not a cable pull). Host killed mid-bracket, device left enumerated, fresh bench opened onto it:

```
[ 0,022s] Opened Pod: ... serial 716F4DA814D79F65
[ 0,034s]   <- VolumeChanged: Volume=6400     orphan frame from the dead session
[ 0,034s]   -> HandshakeRequest               Service has not even asked yet
[ 0,043s]   <- Handshake
```

It arrives **12 ms after the handle opens and before `HandshakeRequest` is sent** — not merely ahead of the `Handshake`, ahead of the whole session. The Pod's panel showed `PND 1` throughout the dead period, which is the same frame seen from the other side.

The consequence was observable, not hypothetical: the bench's simulator starts each process at volume 0, ingested that frame, and then announced `Volume=6400` in its own post-handshake `StateSync` — pushing a value invented from a dead session back to the Pod as authoritative. Real Service reads the actual endpoint rather than believing Pod frames, so that specific corruption is a bench artifact; the dispatch of a foreign-session frame into a fresh session is not.

The rule that makes it harmless is Service-side and cheap — **until a session's `Handshake` has been received, drop every inbound frame on that transport** rather than dispatching it. Note "received", not "requested": the frame can precede Service's own `HandshakeRequest`, so a rule keyed on having *sent* the request would not catch it. This belongs with `PodLink`'s handshake wait (above), not in the message dispatcher.

**Implemented in `PodLink`'s read loop** (2026-09-21), ahead of both the ID read and the dispatcher, for the reason the placement rule above gives. `Forward` already refused to dispatch a pre-handshake frame into a pair, so the corruption described above could not happen; what the read-loop gate adds is that a dropped frame **reports nothing** — before it, an orphan frame that was malformed or carried an unexpected ID still ran through `Report(Warning)` and left the fresh session looking faulty on the strength of a dead one's leftovers. The gate lifts the moment a `Handshake`'s pinned version prefix is readable, compatible or not, so an incompatible Pod's later frames are still answered by the dispatcher as usual.

One interaction worth recording, since the drop rule is easy to misread as stranding the Pod: the orphan frame can be a `ResyncRequest` (observed on the bench — a request armed by the previous host's last bracket arriving at the next one, `docs/clipboard/pod-duplex-test-plan.md`). Dropping it costs nothing, because the `Handshake` that follows makes the Pod live and `ApplyAvailability` sends a forced `StateSync` anyway, which is what the Pod's pending question was waiting for (§16.6).

**`FirmwareVersion` (new)**: `Major.Minor.Patch` as three bytes (u8 each), appended after `ProtocolVersion` per the fixed-offset rule above. Purely informational today — the compatibility check stays `ProtocolVersion`-only (root §5.6) — but carried now because the (undesigned, root §9) future firmware-update flow will need to compare a Pod's current firmware against the latest available to decide whether an update is required, not just display a version string.

### 16.3 Change Brackets

See §3.6 for the echo-suppression mechanism these exist for. `ChangeStart`/`ChangeEnd` bracket *any* Pod-originated audio-property change — a continuous slider drag and a single discrete mute tap alike, uniformly, rather than having two separate mechanisms for the two shapes. Both are empty-payload messages; the sliding timeout is the `change-timeout-ms` runtime setting (§3.8.1, default 1500ms).

### 16.4 Audio Identity (`AudioName`)

Lets the Pod display which audio endpoint it's driving and the right icon (mic vs. speaker) for it. Content is sourced directly from Persistence Manager's stored fields for that endpoint (§3.7): its Auris `name` when set, otherwise the endpoint half of its Windows name (`PKEY_Device_DeviceDesc`, "Headset G635" — not the composed "Headset G635 (Logitech G635/G633s Gaming Headset)", which the 24-character alias would truncate — confirmed by the user 2026-09-14: an endpoint not renamed in Auris shows the name set in Windows), and its `flow` — no separate identity concept, and it inherits that data's persistence guarantees (§6.1) and the reconnect identity of §17.

Sent (forced, not deduplicated) whenever any of the following happens: `Paired` transitions to set, the paired audio entity's identity changes while remaining paired (re-pair to a different card), `AudioAvailable` transitions to set, or **the paired endpoint's own saved name changes while it stays paired** (`set-name --endpoint`, confirmed by the user 2026-09-13 — without this the Pod would show a stale name until its next reconnect). Alias is capped at 24 characters — a display constraint (small round AMOLED), not a wire one; the frame has headroom well beyond that.

### 16.5 Service-Down Detection (no polling)

Two independent, both fully event-driven mechanisms — no periodic Service→Pod traffic exists anywhere in this design, matching root §4.1:

- **Native USB bus events (primary, free)**: built and hardware-confirmed 2026-10-02 (`src/Auris.Pod/CLAUDE.md` §2.7). A disabled device and a PC sleep both suspend the bus, and the Pod shows "No service" at once. Re-enabling mounts the device again and Service starts a new session as usual. Waking from S3 only resumes the bus: this Service is frozen through the sleep with its handle open and carries on with the same session afterwards, so the Pod restores its controls on resume by itself and nothing is asked of Service. Nothing Service-side changed for this.
- **Lazy failure detection (fallback, for a forced-killed Service with the bus otherwise still active)**: USB gives no native signal for this specific case — SOF generation and bus suspend are both driven by the host controller/OS, entirely independent of whether the one application (Service) talking to the device is still alive, so neither can distinguish "Service alive but has nothing new to say" from "Service is dead." Instead, the Pod detects this lazily, riding entirely on traffic it would send anyway: whenever it sends `ChangeStart`/`VolumeChanged`/`MuteToggled`/`ChangeEnd`/`Handshake`, it arms a short local timer (or watches for its own small TX FIFO to back up during a rapid drag). If the send isn't confirmed within a bounded window, the Pod concludes Service is gone and switches its internal status to "Disconnected from the service" immediately. This costs nothing while the Pod sits untouched — the trade-off is that the Pod's idle display is only *guaranteed* fresh at the moment of the next interaction, not proactively while at rest, which was accepted as the right trade for zero background cost.

  **The detection window is a time, but the backlog it permits is a frame count** (measured 2026-09-19, duplex campaign Phase 5 — `docs/clipboard/pod-duplex-test-plan.md`). The Pod keeps emitting into a host that is already gone until that ~1 s window closes, and everything produced in the meantime queues behind the frame stuck in flight. Phase 6 observed no drops after a forced kill and concluded the Pod's 16-slot TX queue could not overflow in one second; that holds only at the gesture rate it was measured at. Under Phase 5's load pacing the same kill produced **135 dropped frames**, because one second at ~164 frames/s is ~150 frames against 16 slots. The bound is 16 slots against *one second × the frame rate*, not against one second. Nothing here needs changing — frames aimed at a host that no longer exists are correctly discarded, and the next session opens with a `Handshake` and a full `StateSync` — but the guarantee must not be restated without the rate it depends on.
- **Graceful shutdown remains explicit and immediate**: `ServiceStopping` (§16.1) is pushed on every ordinary Service stop, so the common case (planned restart, update, clean shutdown) never depends on the fallback above at all — that path only ever matters for the rare forced-kill case.

### 16.6 `ResyncRequest`, and Why Echo Suppression Is No Longer Load-Bearing

Added 2026-09-19 — the first catalog change since v1 was fixed — together with a Pod-side echo filter. Both come from one observation: **§3.6's suppression cannot be made airtight from this side, however careful Service is.** Service decides to suppress *on receiving* `ChangeStart`, but a `StateSync` dispatched a moment earlier is already on the wire and will land after the bracket opened. The decision and the in-flight frame are separated by the link itself, so that window is not an implementation defect to fix — it is structural.

Two consequences, decided with the user 2026-09-19:

- **The Pod filters echoes itself** while a bracket is open, dropping `Volume`/`Muted` and still applying `Flags` (the two are different kinds of fact — see `src/Auris.Pod/CLAUDE.md` §2.7). Suppression here therefore changes status: it remains worthwhile as **traffic control** on a 1 ms Interrupt endpoint and as the thing that keeps a drag visually clean, but it is **no longer what makes the system correct**. A Service bug that echoes by mistake is now a performance problem rather than a correctness one. Do not treat that as licence to relax §3.6 — the echo loop it prevents would still reform — but do stop treating a missed suppression as a protocol violation.
- **`ResyncRequest`** gives the Pod a way to ask for the state it never received. It is always a standalone message, never inside a bracket — it carries no payload and means exactly "give me the status". Service answers with an ordinary `StateSync`, unconditionally: the Pod only asks when its mirror is stale, and a Service that declines has nothing to gain. The Pod arms this on `ChangeEnd`, disarms it on any incoming `StateSync` *or* on a new `ChangeStart`, and asks once per arming rather than repeatedly.

  **Answered by Service as of 2026-09-21**, in `AurisPair` (`PodInputKind.ResyncRequest` → a forced `StateSync`). Until then the message existed in the schema and the firmware sent it, but `PodLink`'s dispatcher had no case for it: it fell through to "unexpected message", so the Pod's one recovery path was a dead end *and* a legal frame put the Pod in `Warning` for the rest of the session. Three things "unconditionally" turns out to mean concretely, each of them a branch that would otherwise withhold the answer:
  - The answer is **forced**, so the dedup of §15.2 cannot swallow it — the Pod asks precisely when the value it holds may already equal the one Service last sent.
  - It is handled **ahead of the operational gate**, so a suspended pair answers too, with the flags-only sync that is the honest state there. If reading the endpoint faults instead, the ordinary endpoint-failure path (§15.2) suspends and sends its own forced sync, so the Pod is still answered.
  - It is **not subject to suppression**: a request that raced a new gesture is answered mid-bracket, and the Pod filters what it must (above). Withholding it here would recreate exactly the silence the message exists to break.

  An **orphan** Pod has no `AurisPair` and therefore nothing to answer it — a legal frame, not a soft error, so it is no longer a `Warning` either. Reaching that state needs a Pod that was orphaned between arming the request and asking, and `unpair` already pushes a `Flags: None` sync that disarms it, so the case is near-unreachable rather than handled; if it ever wants a responder, that is a decision about which component owns it, not a bug fix.

  **Correction, 2026-09-19 (hardware):** this bullet previously ended "a request that goes unanswered because Service is gone is itself traffic that stalls, which §16.5 already detects." That is false, and the disproof is cheap to state — §16.5 keys on a frame *not completing*, which only happens when nobody is reading the pipe. A Service whose read loop is alive but whose answer never comes (a handler blocked on a Core Audio call across a device change, a dropped reply, a bug) completes every frame and stalls nothing. Confirmed against a bench that received the request and deliberately stayed silent: the Pod stayed live, well-formed and permanently stale, and §16.5 never fired. The Pod now treats the unanswered request as its own signal rather than waiting for a stall that will not come (`src/Auris.Pod/CLAUDE.md` §2.8).

This makes recovery symmetric. `change-timeout-ms` (§3.8.1) recovers *Service* from a lost `ChangeEnd`; until now nothing recovered *the Pod* from a lost resync, and it would go on re-asking from a stale base indefinitely — confirmed on hardware, where an unconfirmed bracket left the Pod's mute pinned for an entire session.

**Narrowed 2026-09-19 (hardware).** The pairing below still holds, but it now governs one rare branch instead of every gesture. The Pod keys its wait on *delivery*: a completed USB transfer means the host took the bytes, so once its `ChangeEnd` is delivered the Pod knows Service has it, knows `change-timeout-ms` is irrelevant, and waits only a short grace (250 ms) before asking. The long, `change-timeout-ms`-related wait survives only where the Pod's own TX queue dropped the `ChangeEnd`, which is the case the pairing was genuinely about — Service really is waiting on its sliding timeout there. Full reasoning: `src/Auris.Pod/CLAUDE.md` §2.8.

**`change-timeout-ms` and the Pod's resync wait are one paired setting, and this is the side that owns the pair.** *(Superseded — see the correction two paragraphs below. Nothing computes or owns this pairing; it is a manual calibration guideline. Kept because the reasoning about why the numbers relate is still correct.)* The Pod's wait must sit a notch above this value, because a lost `ChangeEnd` means Service only lifts suppression on its sliding timeout and an earlier request would interrupt a Service that is correctly still quiet. The margin is computed **here**, not on the Pod: the Pod deliberately holds no copy of `change-timeout-ms`, since a copy of a value owned elsewhere that nothing transmits is a number guaranteed to be a guess and silently wrong the moment the real one is tuned. Service sends the Pod the resulting figure; the Pod treats it as an opaque number and defaults to 2000 ms until told (`src/Auris.Pod/CLAUDE.md` §9). Nothing carries it on the wire yet, so today both sides sit on defaults that happen to agree.

**How it will reach the Pod** (decided 2026-09-19): as part of the whole calibration set over the **Bulk data channel**, not as a control-channel message — root §5.3 already earmarks that channel for config payloads, and it removes any size ceiling as the set grows. Whole set, never deltas, at both hops: Nexus sends the complete set to Service over the pipe on an explicit Save, Service sends the complete set on to the Pod. Sent after the link is fully established and the initial `StateSync` has gone out, **never as part of the handshake path** — a failed transfer must degrade to "the Pod runs on defaults", not to "no session". Full reasoning and the Pod-side obligations: `src/Auris.Pod/CLAUDE.md` §9.2. None of it is built; it waits on the Bulk channel and its pause protocol (§14).

**Corrected 2026-09-21, twice over — the paragraph above describes a mechanism that does not exist.** Two claims in it are wrong:

- **"Service sends the Pod the resulting figure"** normally does not happen at all. The figure is the **Pod's own default**, the Pod runs on it with nothing sent, and Service transmits only where a **per-Pod override** was deliberately saved on the PC — which a normal-release installation cannot do.
- **"The margin is computed here"** describes no code and is not intended to. Service does not correlate its own values with a Pod's by any means; an override is an arbitrary value the developer chooses, independent of what Service is running.

What survives is the *physics*, as a calibration guideline rather than an invariant: a Pod asking sooner than `change-timeout-ms` interrupts a Service that is correctly quiet, in the dropped-`ChangeEnd` branch §2.8 narrowed this to. Getting the combination right is manual and the developer's job. §18.2 is the corrected model; the *content* and *route* of a set that does get sent stand unchanged.

### 16.7 Pod Identity (`PodName`, protocol 2)

Added 2026-09-25 with the user, and the reason `protocol_version` moved from 1 to 2: the exact-match policy (root §5.6) then shows a Pod on older firmware as `incompatible`, instead of that Pod receiving an ID it does not know.

It tells the Pod its own saved name (`set-name --serial`), so the main screen can show which Pod this is. The endpoint's name, from `AudioName`, moves to the Pod's future settings panel (`src/Auris.Pod/CLAUDE.md` §4.5). It is a message of its own rather than a field of `AudioName` or `StateSync`, because the two names change independently and a Pod has a name even when it is not paired.

- **Payload**: `Name`, 24 bytes, the same encoding as `AudioAlias` (UTF-8, null-padded, cut on a character boundary). **Empty means "no saved name"**, and the Pod shows its own default ("Auris Pod"). Service never sends a fallback of its own: what to display is the Pod's choice.
- **When it is sent** (always sent, never skipped as a duplicate):
  - when a Pod goes live, which is right after an accepted `Handshake`;
  - for every live Pod at bootstrap and at `reload-state`, because a Pod that went live before persisted state was loaded could not yet be told its name;
  - on `set-name --serial` for a live Pod;
  - on `forget`, which clears the name, so it is sent empty.
- **Ordering**: `PodName` → `AudioName` (if paired, §16.4) → `StateSync`. `PairingManager.SendPodName` queues the frame on the `PodLink` directly, before `RefreshAvailability` hands the pair its update. The pair sends the rest from its own mailbox, so the name is always ahead. An orphan Pod gets `PodName` → `StateSync{None}`.
- **Pod side**: the Pod keeps the name in its RAM mirror and never persists it. It clears it on every session boundary, as it does the audio identity (`src/Auris.Pod/CLAUDE.md` §2.7), and shows the default until told.
- **Not traced** (§20), because it is sent whether or not a pair exists.

Covered by `PodNameTests`.

## 17. Audio Endpoint Identity (v1, decided)

Resolves root CLAUDE.md §9's "stable audio-endpoint identity" open item, surfaced in docs/clipboard/audio-endpoint-identity.md (background/history, now resolved) and docs/clipboard/core-audio-backend.md (the implementation this belongs to). Raw Core Audio endpoint IDs (`IMMDevice::GetId()`) are not used as the persisted identity — they can regenerate on driver reinstall and, for some devices, on a different USB port.

**Not to be confused with §16.4's `AudioName` wire message**, which broadcasts identity *to the Pod* over the control channel. This section is about how Service recognizes an endpoint as the *same* endpoint across reconnects, independently of anything sent over the wire.

**Goals (user, 2026-09-13).** Recognize every endpoint the OS can tell apart, every time: sibling endpoints of one device — opposite flows (a headset's speakers and microphone) and several of the same flow (an onboard card's analog and digital outputs, a professional DAC's outputs) — and two different devices with the same name connected at once. Recognition must survive renames, since names are user-editable in Windows Sound settings (and presented to the user, e.g. in Nexus, for pairing). A replacement unit may take over an absent one's association. The concrete combination of signals below was chosen and verified by Claude on the user's delegation ("use all small OS data… build the combination that you think is the most solid for our scope").

### 17.1 Identity Key and Snapshot

`Audios` (Device Registry, §3.1) and `PersistedAudio` (Persistence Manager, §3.7) are keyed by a **Service-generated GUID**. It is assigned when an endpoint is first discovered, so an unpaired endpoint can already be named in commands, but persisted only once the endpoint is "used" — the same §6.1 Persistence Trigger Rule as every other entity; an endpoint that vanishes unused is forgotten, and gets a new GUID if it returns. The raw Core Audio endpoint ID is a live-only, session-scoped fact ("which physical endpoint this GUID currently resolves to, if any") — never persisted.

Alongside the GUID, Service persists an identity snapshot of small facts Windows exposes about the endpoint. **Only facts a user cannot edit take part in recognition:**

| Fact | Source | Role |
|---|---|---|
| Flow | `IMMEndpoint::GetDataFlow` | Part of every key |
| Slot | Device Topology: reference string of the kernel-streaming filter the endpoint connector is wired to (`\waveout2`, `\global`), and the local ID of that filter pin | Where the endpoint sits inside its device. Driver-defined, so it separates siblings independently of names, ports and reboots |
| Hardware instance ID | Configuration Manager walk from the device of the topology filter the endpoint is wired to — the endpoint node's parent — falling back to the endpoint's device node (§17.3) | Serial (when genuine), location (always), model (without the instance segment) |
| Container ID | `PKEY_Device_ContainerId` from the endpoint's property store, falling back to its device node | Same physical device, when usable (§17.3) |
| Form factor | `PKEY_AudioEndpoint_FormFactor` | Stands in for the slot after a driver change |
| Adapter name | `PKEY_DeviceInterface_FriendlyName` ("Logitech G635/G633s Gaming Headset") | Product, when the hardware node is unknown. Set by the driver, not renamable in Sound settings |
| Endpoint name | `PKEY_Device_DeviceDesc` ("Headset G635") | **Display only** — user-editable |
| Friendly name | `PKEY_Device_FriendlyName` | **Display only** — Windows composes it as "endpoint name (adapter name)"; Service reads the two halves as separate properties rather than parsing that display format |

### 17.2 Match Cascade

Tiers, tried in order. Every key includes Flow.

| # | Tier | Key | Recognizes |
|---|---|---|---|
| 1 | `HardwareSerial` | genuine hardware instance ID + slot | The same unit, in any port |
| 2 | `ContainerId` | usable Container ID + slot | The same unit (for a device without a serial Windows derives it from the port, so it then behaves like tier 3) |
| 3 | `Location` | full hardware instance ID, synthesized or not + slot | The same unit in the same place — how Windows itself tells two identical serial-less devices apart |
| 4 | `Model` | hardware instance ID without its instance segment (`USB\VID_046D&PID_0A89`) + slot | Another unit of the same model, or a serial-less unit moved to another port: a **replacement** takes over |
| 5 | `AdapterName` | adapter name + slot | The same product, when no hardware node could be resolved (e.g. a virtual device) |
| 6–8 | `…ByFormFactor` | tiers 1–3's device part + form factor, no slot | The same unit after a driver change renumbered its filters and pins |

Names never appear in a key, so a rename — while Service runs or while it is stopped — changes nothing about recognition.

**Resolution is global and unambiguous.** Every present endpoint not bound to a persisted entity is resolved against every absent persisted entity in one pass, tier by tier. At each tier an endpoint and an entity are matched only when **each is the only one on its side with that key**: two present endpoints that could claim the same entity, or two entities one endpoint could be, are ambiguous — they wait for a later tier or stay unmatched, never a guessed reassignment (the user's rule of 2026-09-13, "for any strategy we'll use"). Matches leave the pool before the next tier, so a strong match can resolve what is ambiguous further down (a kept unit matched by serial no longer blocks a replacement of its absent twin by model). The pass runs after every arrival, every departure (a departure can lift an ambiguity) and at bootstrap, so the outcome never depends on the order Windows reports endpoints in. Present endpoints already bound to their own persisted entity do not compete. An ephemeral entity carries nothing saved, so absorbing it into the persisted entity it resolves to loses nothing; its ID is announced removed.

A match refreshes the persisted snapshot with the freshly observed values (§17.4), keeping the last known value of anything not observed this time.

### 17.3 Signals and Heuristics

- **Genuine serial.** The hardware instance ID's trailing segment is either a device-reported serial or a Windows-synthesized, topology-derived placeholder (`6&2ee9cfa9&0&0001`). The synthesized form always joins fields with `&`; a serial never contains one. A wrong "synthesized" verdict only demotes the match to tier 3/4. The whole instance ID is the key, never the bare segment, so vendor and product take part.
- **Hardware node.** The endpoint's own property store names only its software device (`SWD\MMDEVAPI\…`), which does not yet exist when an endpoint arrives. Service starts from the device of the topology filter the endpoint is wired to (that node's parent) and walks up with `CM_Get_Parent` to the nearest node that is not a USB interface function (`…&MI_nn\…`): for a composite USB device, the device one level above the interface (§15.2, "Hardware lineage").
- **Unusable Container ID.** `{00000000-0000-0000-ffff-ffffffffffff}` is shared by every device built into the PC, so it counts as absent.
- **Hard limit.** Two identical serial-less units swapped between ports swap identities too — no OS-exposed fact distinguishes them. Windows behaves the same way.

**Observed on the development machine (2026-09-13):**

| Endpoint | Slot | Form factor | Hardware | Recognized by |
|---|---|---|---|---|
| Realtek USB Audio analog output ("Altoparlanti") | `\waveout2#65536` | 1 | `USB\VID_0B05&PID_1B7C\A&2648020B&0&16` (synthesized), system container | `Location` |
| Realtek USB Audio digital output | `\waveout5#65536` | 8 | same | `Location` |
| Logitech G635 speakers (renamed "Headset G635") | `\global#65539` | 1 | `USB\VID_046D&PID_0A89\00000000` — a device-reported but placeholder serial | `HardwareSerial` |
| Logitech G635 microphone (renamed "Headset G635") | `\global#65538` | 4 | same | `HardwareSerial` |
| Logitech StreamCam microphone | `\global#65537` | 4 | `USB\VID_046D&PID_0893\F2A37825` | `HardwareSerial` |
| NVIDIA HDMI (MAG 341C OLED) | `\topo01#65537` | 9 | synthesized, real (monitor) container | `ContainerId` (by the keys; not persisted in the restart test) |

The two G635 endpoints now carry the identical friendly name; the registry history of the Realtek card shows the Microsoft inbox driver's layout, all jacks on one `\msft_wave` filter with distinct pins — the slot separates siblings under both driver models. Verified on the real service: after naming the four sibling endpoints and restarting, each returned to its own audio ID by the tiers above.

### 17.4 Live Metadata Freshness

Audio Watcher's system-wide `IMMNotificationClient` registration (§3.3) carries `OnPropertyValueChanged`; changes of the name properties (`PKEY_Device_FriendlyName`, `PKEY_Device_DeviceDesc`) on **any** known endpoint make the backend re-read it and, if anything changed, re-report it as an idempotent arrival — no per-endpoint subscription. Device Registry refreshes the display names and the persisted snapshot; for a paired endpoint, the Orchestrator's availability refresh re-sends `AudioName` when the name the Pod shows changed (§16.4).

### 17.5 Deferred: Reconciliation UX

An ambiguous match is currently resolved silently (treated as new) rather than surfaced for a human to resolve, because there is no UI to surface it to yet (Auris Nexus, §3 table, is not built). Revisit once Nexus exists if silent-refuse turns out to surprise users in practice.

## 18. Release Variants, and Where Dangerous Commands Live

**Decided and implemented 2026-09-21.** Direction and mechanism both; §18.3 records the mechanism and what remains open. The sections that once described elevation as the gate — §3.8, §3.8.1, §5, §10.2, §15.2, §15.4, §16.1 — have since been revised to match, so this section is no longer the only place the decision is visible, only the place it is argued. Root §4.3/§5.2 carry the cross-cutting half. Per-Pod overrides, §18.2's second scope, grew into their own §19.

### 18.1 The Decision

**Elevation is no longer the boundary for dangerous commands.** Instead there are **two release variants of each PC-side component** — a normal release and a **Dev-Release** — of both Auris Service and Auris Nexus, installed by their own **Dev Installer** (a variant of Auris Setup, root §3/§6). Injection (`SetVolume`/`SetMute`, §16.1) and every other dangerous or developer-only command exist **only in the Dev-Release**: the normal release does not carry them at all.

This replaces the elevation gate rather than layering on it, and it is the conclusion of the reasoning §14 had left open ("elevation should gate things that affect the OS, not tuning of a device the Service itself owns"). A build boundary is the stronger control for this class of command, for the same reason `AURIS_DEBUG_BRIDGE` (§9) is: code that is not in the binary cannot be reached by any caller, elevated or not. It is also the honest one — the risk in `set-volume`-as-the-user or a calibration edit is "a developer breaking their own tuning", not "a non-admin escalating on this machine", and an admin check was never really measuring that.

What this does **not** touch: the pipe's own DACL and the active-console-session check (§10.1). Those answer "may this local process talk to Auris at all", which is a genuine security question and unchanged. `PipeCommandCaller.IsElevated()` and the `Privileged`/`RequiresElevation` flags did not survive in any form — see §10.2, where the user's reasoning for removing elevation outright is recorded.

### 18.2 Calibrations: Fine-Tuned Defaults Everywhere, Editable Only in Dev

**Both Service and Pod ship fine-tuned default magic values** — calibrations, timings, thresholds — and run on them. That is the normal, complete configuration, not a fallback: a normal-release installation never needs a calibration edited, and offers no way to. The Dev-Release is what exposes them for tuning, and it exposes **two distinct scopes**:

- **Service's own values** — `change-timeout-ms` (§3.8.1) and whatever joins it.
- **Each individual Pod's values** — per Pod, not one set shared by all of them.

**An override is the exception, not the configuration (clarified by the user 2026-09-21, correcting this document's own earlier framing).** The Pod's timing values are **the Pod's own defaults**, compiled into the firmware, and a Pod **normally runs on them with nothing sent to it at all**. What Service holds is an optional **per-Pod override**, persisted on the PC and keyed by Pod serial, and it is transmitted **only when a value different from the Pod's default has actually been saved for that Pod**. There is no unconditional per-session push.

This corrects, and is the reason to distrust, the phrasing that ran through §16.6 and `src/Auris.Pod/CLAUDE.md` §9.1 before today: "Service-owned calibrations are re-sent each session". Two things were wrong in it. The values are not Service-owned — the *default* belongs to the Pod, only the *override* belongs to Service — and the send is conditional, so most sessions carry nothing. Read literally, that sentence describes a design in which the Pod has no working configuration until Service speaks, which is the opposite of the intent.

What survives from it, and matters: an override is **persisted on the PC, never on the Pod**, so a Pod moved to another machine arrives carrying none of the previous one's tuning and falls straight back to its firmware defaults. The device's own persistence stays limited to Pod-owned settings — brightness, theme, orientation (`pod_settings.h`) — and that separation is exactly what makes a PC-side override safe. "Per-Pod" therefore means *Service remembers a set per serial*, never *the Pod stores one*.

Delivery, when there is something to deliver, is unchanged and still unbuilt — see §19.2, which owns the detail now that the rest of the feature exists.

**Service never correlates its own values with a Pod's — stated by the user 2026-09-21, and it is the point of the feature.** An override is an **arbitrary value the developer chooses**, sent to a Pod regardless of what Service itself is running, and the same freedom applies to Service's own values. Service does not derive a Pod figure from `change-timeout-ms`, does not check one against the other, does not refuse an override for being inconsistent, and does not push anything merely because its own setting moved. **Finding a working combination is manual calibration and the developer's responsibility** — these are dev tools, and a tool that second-guesses the value you typed is not one.

This retires the mechanism §16.6 described as "the margin is computed **here**, not on the Pod". The *physics* that paragraph identified is real and unchanged — a Pod whose resync wait sits below Service's `change-timeout-ms` will ask while Service is correctly still quiet, in the dropped-`ChangeEnd` branch §2.8 narrowed it to — but it is a **guideline for whoever is tuning**, not an invariant any code computes, enforces or owns. The firmware default's comment in `src/Auris.Pod/src/tunables.c`, which chose 2000 ms with Service's 1500 ms in mind, is exactly the right shape for this: one hand-picked default informed by another, recorded in prose for the next person, with nothing at runtime tying them together.

### 18.3 The Build Mechanism (decided and implemented 2026-09-21)

**Three configurations, declared in `Directory.Build.props` (`Configurations`) and in `Auris.slnx` (`BuildType`), since `Dev-Release` is not a name the SDK knows:**

| Configuration | What it is | `AURIS_DEBUG_BRIDGE` | `AURIS_DEV_TOOLS` |
|---|---|---|---|
| `Debug` | Bring-up. Everything. | yes | yes |
| `Dev-Release` | A release build carrying the developer surface. | no | yes |
| `Release` | What a normal user installs. | no | no |

**Two symbols, neither derived from the other, and neither derived from `!= Release`** — which was ruled out when this was still open, and which is what the old single-gate condition would have done. The debug bridge is bring-up instrumentation, an alternate transport standing in for hardware (§9); the dev surface is what a developer uses against a *real* Pod. Different audiences, and `Debug` happens to get both only by being the superset. **The user decided the bridge belongs to `Debug` alone** (2026-09-21): a Dev-Release talks to hardware, which is the thing the bridge exists to do without.

`Dev-Release` states `Optimize`/`DebugType`/`DebugSymbols` explicitly, because the SDK treats only the literal name `Release` as a release build. Without that it would be a debug build wearing a release name — the two release variants must differ in included code and in nothing else. The whole mechanism is two small property groups in one file; the "avoid duplicating property blocks" worry this item once carried did not materialise.

**A command declares itself Dev-only by not being declared at all**, which is the outcome this item hoped for: the catalog in `CommandRouter`'s constructor is the single source for routing, validation and `help` alike (§5), so a `#if AURIS_DEV_TOOLS` around an entry removes the command *and* its help *and* its option schema together. There is no runtime flag to leak the existence of something a build cannot do. Same shape for a setting definition (§3.8.1) — dev-only settings are absent from the catalog, not marked in it.

**The `Privileged` flag and `SettingInfo.RequiresElevation` are gone**, along with the whole elevation concept (§10.2) — the user's decision, on the grounds that elevation should mean "this affects critical areas of the OS" and Auris Service affects none. Removing `RequiresElevation` from `SettingInfo` rather than keeping it as a vestigial `false` was the choice the open item left: it is a wire contract, but with Auris Nexus unbuilt there is nothing to break, and a permanently-`false` field is a lie a future reader would have to research.

**Per-Pod overrides live in `state.json`** and their commands, shape and lifecycle are §19 — split into their own section because they turned out to be a feature rather than a footnote. `settings.json` was not also needed: Service's own dev-editable value (`change-timeout-ms`) was already a runtime setting there, and making it dev-only took a `#if` around its definition and nothing else.

Still open, and not blocking anything built so far:

- **Delivery of an override to the Pod** — the Bulk data channel that carries it is unimplemented (§19.2). This is the one visible gap in §19: an override is saved and reported, and reaches nothing.
- ~~Whether the Dev Installer is a variant of Auris Setup or a second component~~ — **a variant** (decided 2026-09-22): the same Inno script, fed the `Dev-Release` build, marked `-dev` in its file name (`src/Auris.Setup/CLAUDE.md` §2–§4). Still open: whether a normal and a Dev installation can coexist on one machine — the single-instance guard is scoped to the data directory (§7 step 0), so they can in principle; moot during beta, where only Dev is released (`src/Auris.Setup/CLAUDE.md` §10).
- **Whether Nexus's Dev-Release is only a UI for the above or carries dangerous behaviour of its own.**

## 19. Per-Pod Tunable Overrides (implemented 2026-09-21, except delivery)

The concrete shape of §18.2's per-Pod half. A Pod's timing values are the Pod's own, compiled into its firmware, and it **normally runs on them with nothing sent to it**; what Service holds is an optional override a developer deliberately saved for one unit. Everything here is `#if AURIS_DEV_TOOLS`.

### 19.1 The Catalog and Its Storage

`PodTunableCatalog` (`Pods/PodTunables.cs`) declares the three overridable values, mirroring `src/Auris.Pod/src/tunables.c`:

| Key | Pod default | Meaning |
|---|---|---|
| `resync-timeout-ms` | 2000 | How long the Pod waits for Service's resync when its own `ChangeEnd` never reached the host |
| `service-stall-timeout-ms` | 1000 | How long a frame may sit in flight before the Pod concludes nobody is reading it |
| `resync-grace-ms` | 400 (250 until 2026-09-25) | How long the Pod waits for something it has reason to expect immediately, after the prompting frame was delivered |

Range is 200–10000 ms, the same bounds the firmware clamps to. **Service rejects an out-of-range value rather than clamping it**: clamping silently hands a developer a different number than the one they typed, which §18.2 rules out; refusing tells them.

The defaults above are **reported, never used**. Service does not compare an override against them, against `change-timeout-ms`, or against anything else — §18.2's "Service never correlates its own values with a Pod's" is a property of this code, not an aspiration. They exist so a developer can see what an override departs from. Their one cost is that they are a copy of a figure owned by the firmware, and a firmware change moves them out of step; the only consequence is a stale number on screen, which is why the copy is acceptable here and a copy of `change-timeout-ms` on the Pod is not (`tunables.h` explains that asymmetry from the other side).

`PodTunables` is a record of three nullable `ushort`s, null meaning "nothing saved", and it is both the in-memory shape on `PodEntry` and the persisted one on `PersistedPod` — one record rather than a domain/persistence pair that could only ever be identical. It is **kept per Pod, on the PC, keyed by serial** (§18.2): a Pod moved to another machine arrives carrying none of it. An override counts as a saved attribute under §6.1, so a Pod that has one survives absence, and `forget` drops it with everything else. Adding the field is `state.json` **2.2**, an additive minor bump (§3.7) — every Pod that has no override serialises no `tunables` at all, which is almost all of them.

### 19.2 Delivery: Not Implemented

Nothing carries an override to a Pod. Delivery is the whole set, over the Bulk data channel, after the link is established and the initial `StateSync` has gone out (§16.6, root §5.3, `src/Auris.Pod/CLAUDE.md` §9.2) — and that channel has no application logic behind it on either side. `set-pod-tunable` therefore says so in its reply, and `PodTunableInfo.Delivered` is `false` everywhere, rather than a saved override looking like an applied one.

This is the expected steady state rather than a defect in the feature: both sides sit on defaults that agree by construction (Service's `change-timeout-ms` of 1500 ms against the Pod's `resync_timeout_ms` of 2000 ms, the notch §16.6 wants), so nothing needs sending until someone deliberately tunes a unit. What is missing is the last step of a path that is otherwise complete: the values are declared, validated, saved, reloaded and reported.

## 20. AurisPair Trace Stream (designed, implemented and tested 2026-09-21)

> **Writing the tests for §20 and §21 found three defects in §20**, all fixed in the same change (details in §20.8):
> a second session at `semantic` received nothing while another traced at `frames`; a bracket cut short by a
> suspension vanished with no summary and left its id on later frames; and `trace` replied before any pair knew it
> was being traced. Nothing in §21 needed a fix.

A read-only live view of what an AurisPair is doing, pushed over the ordinary pipe as events, for a dev-tools terminal in Auris Nexus. Everything here is `#if AURIS_DEV_TOOLS` (§18.3) — a normal release does not carry the commands, the events, or the emit sites.

### 20.1 What Is Traced, and Why AurisPair

The subject is **AurisPair** (§3.6), not the two links it owns. PodLink and AudioLink move bytes; AurisPair is where the decisions live — whether a Pod event is forwarded to the endpoint, whether an audio change is echoed back as a `StateSync` or swallowed as our own, whether a change bracket is suppressing, whether input is being discarded as residue from a previous pairing (§3.15). Those decisions are exactly what is invisible today: a suppressed event and an event that never happened look identical from outside the process.

Firmware-internal counters are explicitly **not** in scope. They belong to the Pod, and Service does not know them.

**Pipe commands are traced as causes, from every session, without naming the session** (decided 2026-09-21, §14). Otherwise a terminal watching a pair while a second client acts sees an effect with no visible cause. Each is an atomic occurrence with origin `command`:

- **Addressed to the pair**: `set-volume`, `set-mute`, `toggle-mute`, `force-resync` — including one **refused** because the pair was not operational, which level 1 must not swallow (§20.2).
- **Reaching the pair indirectly**, noted just ahead of the effect they cause: `set-name` on the paired endpoint (a new `AudioName` follows), `unpair` and `forget` (the pair's last event), `pair` (on the pair being replaced, then on the new one), `drop-pod` (the suspension that follows), `reload-state` (on every pair before it is destroyed, and again on every rebuilt one), and `inject-volume` / `inject-mute` (since 2026-09-30, §22.2: the bracket the Pod replays has origin `pod` like a real finger, so the note ahead of it is the only thing that tells it apart; posted once the frame is accepted, so a refused injection leaves none).

The note is posted into the pair's own mailbox, so it is ordered with everything else the pair does, and a pair being torn down drains it before it goes. `AurisPair.NoteCommand` and its `PairingManager` wrappers are `[Conditional("AURIS_DEV_TOOLS")]`, so a normal release does not even post the message.

### 20.2 Two Verbosity Levels: an Abstraction Axis, Not an Interestingness One

The level chooses **granularity**, not which occurrences matter:

| Level | What it emits |
|---|---|
| 0 | Nothing. Default. |
| 1 | One event per **semantic occurrence**. A whole change bracket (`ChangeStart` → n × `VolumeChanged` → `ChangeEnd`, §16.3) collapses into a single "volume changed 40 → 55" event. |
| 2 | Every frame as it is handled, **plus** the level-1 summary emitted on bracket close. |

Coalescing costs almost nothing to build because AurisPair already tracks the bracket for functional reasons (`_suppressing`, `_lastChangePacket`, the `ChangeStart`/`ChangeEnd` handling). Level 2 taps each frame; level 1 taps the same state machine on close. One source, two taps, level 1 being level 2 with the frames suppressed.

Three consequences that are part of the design, not accidents of it:

- **Level 1 is retrospective.** A summary can only be emitted once the bracket closes, so a drag in progress shows nothing until the user lets go. Level 2 is live. That is the real trade between them, and it is worth a word in the viewer's UI, because otherwise a slow gesture looks like a wedged service.
- **A bracket closes two different ways**, and the summary must say which: a real `ChangeEnd`, or the sliding `change-timeout-ms` expiring without one (§3.6). The second means a Pod that stopped talking mid-gesture, which is the more interesting case, and collapsing both into "volume changed" would hide it.
- **Level 1 must never be silent when something happened.** A bracket discarded entirely — swallowed as stale residue (§3.15), or dropped because the pair was not operational — still emits one event saying it was discarded and why. An abstraction that lies by omission is untrustworthy exactly when it is needed.

Occurrences that are already atomic — handshake outcome, a forced resync (and **which** of its call sites fired, which nothing records today), operational ↔ suspended transitions, endpoint faults — have nothing to bundle. They appear identically at both levels. The rule is therefore "one event per semantic occurrence", which means coalescing for brackets and identity for everything else.

### 20.3 Event Shape

Two distinct event names rather than one event with a flag, so a client cannot confuse them by accident and a viewer can style them without parsing anything:

- **`trace-frame`** — one handled frame or decision. Fields: `serial`, `bracket` (nullable), `seq`, `ts`, and the decoded payload.
- **`trace-summary`** — one semantic occurrence. Fields: `serial`, the same `bracket`, `seq`, `ts`, plus the span it covers (`first-ts`, `last-ts`, `frame-count`), how it terminated, start and end value, direction of origin (Pod touch vs. external mixer change), and duration.

The fields that carry the grouping:

- **`serial`** — which pair the event came from. Required for `--all`, where several pairs interleave.
- **`bracket`** — an id issued when a bracket opens, stamped on every frame in it, repeated on its summary. This is the join key, and it exists **before** the summary does, which is what makes live grouping possible: a viewer seeing an unknown `bracket` opens a provisional group and indents subsequent frames under it, then fills the header in when the summary lands. Scoped **per pair**, so the viewer's key is `(serial, bracket)` and each AurisPair owns its own counter as a field on its own loop — no shared counter, no cross-pair contention on a hot path.
- **No bracket** for the atomic occurrences above. They render flat and never get a header, which a viewer must be able to tell or it waits forever for a summary that is not coming. **On the wire this is an absent `bracket` key, not an explicit `null`**: the pipe omits every null field (`PipeProtocol.JsonOptions`, `WhenWritingNull`), as it does for every other nullable field on every DTO. A viewer must treat a missing `bracket` as atomic — test for absence or null together (`data.bracket == null` in JavaScript, a nullable property after deserializing in C#), never `=== null` or a raw `GetProperty("bracket")`, which throws. Decided 2026-09-21 over always writing the key or adding an explicit `atomic` marker: one rule for the whole pipe beats one exception for one field.
- **`seq`** — per-pair monotonic, for stable ordering and gap detection.
- **`ts`** — Service-side, sub-millisecond. Pipe delivery order under load is not occurrence order.

The rendering — summary pushed above its frames, indented, coloured — is Nexus's problem. What this section fixes is that the data makes it *possible* without inferring anything from arrival order or timing, which both `--all` interleaving and timeout-closed brackets would break.

**Emitting the summary at level 2 as well** was considered for confusion risk and kept: the distinct event name and the explicit covered span make it unmistakably retrospective, and a reader can verify a group at a glance by checking the frame count against what was printed. It also means a raw trace is readable without a second terminal running alongside it. The covered span earns its place twice over — for a timeout-closed bracket, the gap between `last-ts` and `ts` is visible, and that dead time is itself the reason the bracket closed.

### 20.4 Subscription and Addressing

`trace --serial <S> --level <0|1|2>`, and `--all` meaning every pair **including ones created later** — otherwise multi-Pod testing means re-subscribing by hand after every pairing.

- **Subscriptions live on the UI Pipe Session, keyed by serial — not on the AurisPair instance.** Pairs are constructed and destroyed by `pair`/`unpair`/`forget`, so an instance-held subscription would go dark across a re-pair, which is precisely the moment §3.15's residue swallowing is worth watching. For the same reason `trace --serial` on a Pod with no pairing is **accepted**, not refused: it arms the trace and starts emitting once the pair exists.
- **Effective level per pair = the maximum any subscribed session asks for**, and **delivery is filtered per session** against that session's own subscription. This pairing is the whole answer to "can two sessions trace at once": they can, because each session has its own outbound channel so nothing interleaves between them, and because a session watching at `semantic` is never handed raw frames merely because another session asked for them. Exclusive ownership was considered and rejected — it would still need the same disconnect-release plumbing, plus a `conflict` at the moment someone most wants to look at something. Production stops entirely when the last subscriber drops. An explicit `--serial` wins over `--all`, so one pair can be watched in detail while the rest stay at summary level.
- **The subscribing session is identified by `ICommandCaller.Id`**, which is now the UI Pipe Session's own id. It had been a freshly generated Guid unrelated to any session, used only as a log description; that was a wrong lead in the logs as well as unusable here. It is not an authorization token — nothing is decided from it (§10.2).
- **Recomputation must also fire on disconnect, including an abrupt one.** A dev terminal that is killed rather than closed would otherwise leave its pair tracing forever with nobody listening. `UI Pipe Registry` already unregisters on disconnect; this hooks the same place.

### 20.5 Zero Cost When Off

Two layers, because "off" means two different things.

**In `Release`, the code is not there.** `[Conditional("AURIS_DEV_TOOLS")]` on the tracer methods: the compiler removes the call sites *and* their argument expressions, so nothing survives into the binary. This is the sanctioned pattern for gating **outside** the command layer — §18.3's "declares itself Dev-only by not being declared" works for a catalog entry, but trace emit sites sit inside AurisPair's hot path, and scattering `#if` through a state machine invites a gated block drifting out of step with the code around it.

**In `Dev-Release` with tracing off, the pair builds nothing.** The decision is local and happens *before* construction — no trace object allocated, no bracket id issued, no timestamp taken, nothing handed to the Orchestrator for a downstream filter to discard. Filtering at the registry would still pay an allocation and a mailbox hop per frame, which is the cost this design exists to refuse.

What makes that structurally true rather than merely intended: the effective level is **pushed to each pair** when subscriptions change, as a message through that pair's existing mailbox, and held as a plain field on its loop. The pair never asks anyone at emit time — no registry lookup, no subscriber count, no shared state read, and therefore no `volatile`, no `Interlocked` and no lock, since only the loop ever touches it (§4). The guard is a field compare, and failing it means control never enters the block that would build anything.

Two traps that would quietly undo this:

- **Argument evaluation must sit behind the guard.** `Trace(2, new FrameTraced(...))` allocates the record before the call decides to discard it. The check comes first; the payload is constructed inside it.
- **Trace-only bookkeeping must not be maintained when off.** The bracket state that already exists for functional reasons costs nothing extra, but the bracket id counter, the first/last timestamps and the frame count are the tracer's own, and incrementing them for nobody is exactly the creeping overhead being guarded against. The consequence is that arming a trace **mid-bracket** yields a summary whose counters missed the frames already gone by; per §20.2's never-silent rule it is emitted flagged `partial`, rather than suppressed.

### 20.6 Backpressure

A trace flood can only hurt the session doing the tracing, since outbound queues are per-session (§3.10) — a normal client is unaffected, which falls out of the existing design for free.

For trace events specifically the policy is **drop plus a dropped-count marker** (`trace-dropped`, carrying the count), not the hard disconnect that a full queue triggers for state events. Dropping the terminal during the exact burst being observed is the worst available outcome; the hard disconnect stays where a gap really does mean divergence. `trace-summary`'s `frame-count` then closes the loop: a viewer that received fewer frames than the summary claims knows some were eaten and can render "12 of 15 shown" rather than presenting a partial bracket as a complete one.

**It is the newest trace line that is dropped, not the oldest** — this section said drop-oldest until the implementation found the reason it cannot be. A session has **one ordered outbound channel** shared by responses, state events and trace lines (§3.10), so "drop the oldest" would mean discarding whatever sits at its head, which may be a command's response or a state event. That is precisely the divergence the hard disconnect exists to prevent, reintroduced through the back door. Dropping the newest trace line is the only variant that leaves both untouched, and the marker makes the gap visible either way.

### 20.7 Not Log Access

This does not contradict §11's "no log-query command in the command surface". A trace event is structured state about one pair's decisions, produced on demand and never written to disk; the file and Event Log channels are untouched, and nothing here reads, queries, filters or paginates them. Mirroring Serilog into the pipe was considered for this purpose and rejected: it would have needed the sink to suppress its own subsystem to avoid a feedback loop (a log line about a pipe write causing a pipe write), would truncate against `MaxLineBytes`, and would hand a client formatted text to re-parse instead of a typed event.

### 20.8 What the Tests Found (2026-09-21)

Three defects, each a place where the implementation contradicted a rule already written above:

- **Summaries were delivered at the production level, not at `semantic`.** `PairTracer` tagged summaries and atomic events with the pair's effective level, so while any session traced at `frames` they were tagged `frames` and a `semantic` session's delivery filter rejected them — it received nothing at all, which §20.4's "two terminals at different levels do not fight" rules out. Frames are tagged `frames`, and everything else `semantic`, whatever is being produced.
- **A bracket cut short by a suspension disappeared.** Losing either side mid-gesture cancelled suppression without telling the tracer, so level 1 went silent — against §20.2's third consequence — and the dead bracket's id was stamped on the frames that followed, filing them under a gesture that no longer existed. Such a bracket now closes as `discarded` with the reason (the Pod or the endpoint went away, the endpoint changed, the endpoint faulted), and its id is released. The endpoint-fault path had deliberately emitted nothing ("its summary would be fiction"); a `discarded` summary is not fiction, and silence was the thing §20.2 forbids. `PairTracer` also now releases a bracket's id when tracing is off, so one opened before the level dropped cannot resurface later.
- **`trace` replied before any pair knew.** The subscription change reached the pairs through a queued Orchestrator message handled *after* the reply, so "OK: tracing" could reach the client ahead of the level, and what happened in between was missing from a trace the client had been told was running. The router, already on the Orchestrator's loop, now pushes levels to the pairs before replying.

**One race is inherent and both outcomes are right.** Removing a paired endpoint suspends the pair either through discovery (`suspended`) or through a Core Audio echo still in flight reaching the dead endpoint first (`endpoint-fault`, then the `discarded` bracket). A viewer must treat either as the suspension. The tests accept both rather than pinning one.

**A wire detail §20.3 did not match.** It said a `bracket: null` must be *explicit*; the pipe omits null fields, so an atomic event arrives with no `bracket` key at all. Resolved the same day by correcting the text rather than the wire (§20.3): absent means atomic, consistent with every other nullable field on the pipe.

## 21. Pipe Surface Audit (2026-09-21, built and tested the same day)

An audit driven by the question "what can a client **not** see or do", run against the whole Service rather than against the catalog. The finding on completeness: **the implemented catalog matched §15.4 exactly, and no bare-minimum command was missing** — what was missing is observability and recovery. The buckets below are the user's; everything in them is now built except where stated.

One defect found in passing and fixed: `set-name` with neither `--serial` nor `--endpoint` fell into `Require("endpoint")` and reported a misleading "missing --endpoint" instead of naming the real problem, which is that neither target was given. ~~A second, that `set-volume`'s `--level` is declared optional and required only at runtime~~ — **this was wrong and is withdrawn**: `CommandOptionDefinition.Range` already defaults `required: true`, so the schema catches it like any other required option, and `ParsedCommand.Require` produces the identical message text anyway. It came from reading the call site without reading the factory default.

**Broadcast when it changes.** `pair-changed` is the notable absence — pair state is pull-only today (`pair-status`), so a client must poll it, which contradicts root §4.1. `source-health-changed` for a discovery source dying or returning — **built 2026-10-01**, once there was something to detect: a source reports its own death through `OnSourceFailed` on its discovery sink, from an error it just observed (the debug bridge's accept loop giving up, the WinUSB event loop ending unexpectedly — observed by continuation), and is then `died` in `health` until `re-enumerate` stops and restarts it. Core Audio reports nothing: a Windows Audio restart was measured not to kill it (measured with a throwaway probe; `git show e5b02cd:docs/clipboard/discovery-source-health.md`). The event is pushed on every state change, startup included. Two DTOs want widening with state that already exists and is currently unreachable or reachable only inside an error string: `PairStateInfo` with `pod-live`, `audio-present` and `swallowing-stale-input` (§3.15); `PodInfo` with `status-detail`, the reason behind `warning`/`incompatible`/`handshaking` that PodLink computes and the Orchestrator then discards — the single most useful missing field for anyone driving the pipe.

**Reads that do not exist.** `describe-environment` (data/settings/log paths, build variant, real-USB vs simulated backend, debug bridge on/off — a client cannot currently tell which Service it is talking to). Per-source health, and whether the Event Log sink is actually registered or was skipped (§11). Persistence facts: on-disk schema version, dirty flag, and **whether `state.json` was quarantined at load** — a corrupt state file currently looks exactly like a fresh install (§3.7). `list-rejected` for USB devices seen and refused (wrong VID/PID, unopenable, no usable Interrupt pair), since "I plugged it in and nothing happened" is undiagnosable today.

**Recovery.** `re-enumerate [--pods] [--audio]` — re-running the root §5.5 bootstrap pass, and the strongest item on this list: a dead Core Audio watcher or a missed arrival was recoverable **only** by restarting the Service. It is a genuine user-facing repair, not a test lever, so it is in the normal release. Neither flag means both. It also **retries `StartAsync` on a source that failed to start**, which is the case it exists for — re-enumerating a source that was never running would have missed the point. A source that cannot repeat an enumeration says so (`not-supported`) rather than silently doing nothing.

~~`retry-pair --serial`~~ — **dropped**: `re-enumerate --audio` re-reports endpoints, which triggers `RefreshAvailability`, which is exactly what un-sticks a pair whose AudioLink failed to subscribe. A second verb for the same mechanism would have been surface without capability.

**Dev-Tools only.** `drop-pod --serial`, forcing a detach to simulate departure without unplugging — note `forget` does not do this, it clears saved attributes and leaves the session live. It is one-way on its own — nothing reconnects the Pod by itself, the same shape as Windows' own "safely remove", which is the point — but a manual `re-enumerate` brings a still-present USB Pod back as a fresh session (**changed 2026-09-29, Nexus backlog J3**: USB discovery used to keep the path attached to the closed transport, so re-enumerate skipped it and only a physical replug worked; discovery now forgets a path when the service disposes its transport). `reload-state`, which re-reads the file and reconciles as bootstrap does (§7 step 3) — every runtime pair is destroyed and rebuilt, so a live working pair really is torn down, which is why a normal release does not carry it. `save-now`, forcing a write even when nothing is dirty. The §20 trace subscriptions.

`list-rejected` went into the **normal** release rather than dev tools: "I plugged it in and nothing happened" is a user's first question, and answering it needs no developer context.

**Deliberately not pursued**, each for a reason: a `can-pair` dry-run (`AudioInfo.PairedSerials` already answers it), per-event subscription filters, and volume/mute on an unpaired endpoint — the last because Nexus is a pairing console rather than a mixer (§18.2's division of labour), which is the user's call and is what makes `AudioInfo` carrying no live volume/mute acceptable.

## 22. First Run Against a Real Pod (2026-09-22)

Auris Service's own WinUSB backend (§3.2), driven for the first time against a physical Pod — until now `tests/Auris.PodTestBench/` had proven the path, not this code. Debug build via its own exe (Development environment, real Core Audio), one Pod (serial `716F4DA814D79F65`, firmware 0.1.0 at HEAD), paired with the Headset G635 capture endpoint. Observed through a persistent JSON-mode pipe session with `trace --all --level frames` (§20), plus the Pod's own screen, reported by the user. The bring-up checklist this closes is `docs/clipboard/winusb-backend.md`.

### 22.1 Results — every step passed

| Scenario | What was observed |
|---|---|
| Arrival | Descriptor read, identity check, `HandshakeRequest` → `Handshake` → `orphaned` in ~14 ms; Pod shows "not paired" |
| Pair | `operational`, forced `StateSync`; `AudioName` confirmed on screen (endpoint half of the Windows name, mic icon, 100%, unmuted) |
| Service → Pod | `set-volume`/`set-mute` → endpoint → `StateSync` in ~8 ms. A Windows-mixer drag 40→70 arrived as 30 one-percent ticks, each relayed within ~5 ms |
| Pod → Service | A 42-tick drag in one bracket, every Core Audio echo held (§3.6); forced `StateSync` within 1 ms of `ChangeEnd`, so the Pod never needed its `ResyncRequest`. Mute taps: single-toggle brackets, the late echo skipped as identical |
| Injection (§16.1) | `inject-volume`/`inject-mute` came back ~10 ms later as well-formed Pod brackets and actuated the endpoint |
| Unplug / replug | Departure in <1 ms, pair `suspended` with association kept; replug → `operational` + forced `StateSync` ~9 ms after arrival |
| Service killed | Pod kept showing connected (expected, §16.5); first touch → "no service" after ~1 s |
| Restart, Pod already plugged | Bootstrap (§7) matched the endpoint by `HardwareSerial`, pair operational, no `warning` — the orphan frame left by the killed session (§16.2) did no harm (dropped frames are deliberately unreported, so its presence is not proven) |
| Graceful stop | `service-stopping` on the pipe, and the Pod showed "no service" at once, untouched — `ServiceStopping` reaches the Pod |
| Device Manager Disable/Enable | Query-remove path (§3.2): handle released, Pod `disconnected`, no veto or restart prompt, nothing in the System log; Enable → operational. The Pod itself kept showing operational while disabled — see §22.2 |
| Unplug mid-drag | The open bracket closed as `discarded — the Pod went away mid-gesture` (§20.8), suppression cleared, no residue after replug; the read in flight ended as closed (no `IOException`, no hang); the replug synced the last *actuated* value, matching the Pod's screen |

An unplanned burst worth recording: two seconds after the first pair, the G635's mute flipped 12 times in ~80 ms — its worn flip-to-mute boom bouncing, not Auris. Every flip was relayed as its own `StateSync` and the Pod ended correct; no Service-side debouncing is wanted for this (the Pod's mirror is a newest-value mailbox, `src/Auris.Pod/CLAUDE.md` §3.3).

### 22.2 Findings — none of them broke anything

1. ~~**`AudioName` is never traced.**~~ **Fixed 2026-09-25**: `AurisPair.SendAudioName` now emits an atomic `audio-name` trace event with the alias and flow. `PodName` (§16.7) is not traced: it is sent to a Pod whether or not it has a pair, and §20 traces pairs.
2. ~~**`inject-volume`/`inject-mute` leave no `command`-origin summary**, unlike `set-volume`, so an injected bracket is indistinguishable in a trace from a real finger.~~ **Fixed 2026-09-30**: both now leave a command note on the pair ahead of the bracket the Pod replays (§20.1); `TraceTests.Injection_IsTracedAheadOfTheGestureThePodReplays`.
3. ~~**`pod-changed` is pushed twice on some transitions** — seen for `handshaking` on every arrival and for `disconnected` on every departure, same payload. Harmless given idempotent snapshots (§14), but noise for Nexus.~~ **Fixed 2026-09-30** where every push passes, not at each caller: `EventPublisher.PodChanged` skips a snapshot equal to the last one it pushed for that Pod (forgotten when the Pod is removed). The arrival duplicate was the arrival itself and the session's first `handshaking` report both announcing the same state, and is reproduced by `PodEventTests.Arrival_PushesEachStateOnce`; the departure one did not reproduce with simulated Pods (a hardware ordering of transport-closed versus device-removal), which is why the fix sits at the single choke point rather than at a call site. `pod-changed` now means the Pod's snapshot changed.
4. ~~**The Win32 code behind a "closed" transport is not logged.** `WinUsbPodTransport.IsClosed` swallows it, so a surprise removal is known to map to one of the recognised codes (it did not surface as an `IOException`) but not to which one.~~ **Fixed 2026-09-30**: a read that ends as closed logs `Pod {serial} transport closed on read: {error} ({code})` at Information, beside the Orchestrator's own "transport closed" line — once per disconnect, and visible on an installed Service at its default level. The transport now takes the opener's logger and the Pod's serial. **Seen on hardware 2026-10-01** (installed 0.4.0-beta.1, Pod paired, cable pulled): a surprise removal was `ERROR_GEN_FAILURE` (31), already in `IsClosed`'s set — read closed, Pod departed and pair suspended within 40 ms. A second unplug the same day, on a Development Service, was `ERROR_NO_SUCH_DEVICE` (433), also in the set: a surprise removal does not report one fixed code, which is why `IsClosed` keeps the whole set. A Device Manager Disable ends the read as `ERROR_OPERATION_ABORTED` (995). Closed.
5. ~~**A disabled device is invisible to the Pod.**~~ — **fixed 2026-10-02, firmware 0.5.0.** The premise was wrong: disabling does suspend the bus, which the Pod could not see only because nothing handled `tud_suspend_cb`. It does now, and shows "No service" at once (`src/Auris.Pod/CLAUDE.md` §2.7).

### 22.3 Still not verified

- ~~Everything under `NT SERVICE\AurisService` (§10.7, §14)~~ — **verified 2026-09-22** once Auris Setup existed (`src/Auris.Setup/CLAUDE.md` §11). One observation from that run, after a long idle the first tap was lost, turned out to be Pod-side and is fixed in firmware 0.5.0 (`src/Auris.Pod/CLAUDE.md` §5.4).
- The vetoed query-remove branch — no natural trigger was found.
- ~~The WinUSB `CancelIoEx` ordering race as such~~ — hardware cannot force it, so it is now driven deterministically by `WinUsbTransportRaceTests` (2026-10-01, §3.2), which also found the defect recorded there.
- The §8 `ShutdownPhaseHints`: a console-hosted stop took ~20 ms, which says nothing about SCM behaviour.

A harness note for whoever repeats this: `taskkill /PID` (without `/F`) on a Service hosted in Windows Terminal **kills** it — no shutdown sequence runs. Host it under `conhost.exe` and deliver a real Ctrl+C (`AttachConsole` + `GenerateConsoleCtrlEvent`) to get a graceful stop.

## 23. Pod Firmware Update

Decided 2026-10-03; **built and hardware-confirmed the same day** (§23.8). The cross-cutting contract, including the user's flow, is root `CLAUDE.md` §5.7; the Pod side, including why this shape beat the alternatives, is `src/Auris.Pod/CLAUDE.md` §10; the Nexus side is `src/Auris.Nexus/CLAUDE.md` §11, built the same day. The spike's loader client (branch `spike/pod-firmware-update`, commit `c6859d5`, `tools/debug/fw-update-bootsel/PicobootClient`) was the reference for the port.

### 23.1 The flow

1. Nexus hands Service a staged image path and a Pod serial. Service checks the image (§23.5) before touching the Pod, and refuses a serial it does not know as an Auris Pod (§23.4).
2. **Getting the Pod into the loader** — automatically when its firmware supports it, otherwise through the user (§23.4). Automatically: Service sends `EnterLoader` (§16.1, root §5.7); the Pod shows its *updating* screen, answers `EnterLoaderAck` once that frame is on the panel, and reboots into the loader. Both messages are pinned like the handshake (§16.2) and have no payload; the Pod handles `EnterLoader` before its compatibility check, so it is obeyed at any `protocol_version`. Decided 2026-10-03 over a variant whose ack echoed a request token: one request per session, followed at once by a reboot, leaves no stale ack to tell apart. **The update state starts at the ack**: no ack means nothing changed, and the update fails cleanly — or falls back to the manual path.
3. Service finds that Pod's loader (§23.2), reads the slots to decide what to write (§23.3), writes under the rules of §23.3, verifies by read-back, and reboots with `FLASH_UPDATE` naming the slot it wrote.
4. The new image starts, confirms itself (`src/Auris.Pod/CLAUDE.md` §10.5) and handshakes as usual. If it never confirms, the boot ROM returns to the previous slot and the old firmware handshakes instead; Service sees the old `FirmwareVersion` (§16.2) and reports the update as failed.

Measured: writing and verifying a full Auris image (95 sectors) takes ~7.5 s; with the reboots and the handshake the Pod is unusable for ~10–15 s. A verify failure, an interrupted transfer or a Service crash leaves the Pod in the loader, where it can be retried (§23.4, case "already in the loader").

### 23.2 Finding and driving the loader

- **Discovery, event-driven**: the loader declares its own WinUSB device-interface GUID, `{bc7398c1-73cd-4cb7-98b8-913a8fca7bf6}`, and Windows binds it with no driver install. Service registers for arrivals of that interface the way it already watches Pods (§3.2) — no polling (root §4.1).
- **Matching it to a Pod by serial**: the loader reports the Pod's own USB serial. Entered by the firmware (drive disabled), the loader is a single-interface device and the serial is in the interface path (`\\?\USB#VID_2E8A&PID_000F#<serial>#{…}`). **Entered by the button**, its drive is enabled, the device is composite, the PICOBOOT interface path carries `&MI_01` and an instance id instead — the serial is on the **parent** device, one `CM_Get_Parent` away.
- **Hiding the drive of a button-entered loader**: once such a loader is matched to a known Pod, Service's first act is `REBOOT2` with type `BOOTSEL` and the flag that disables the mass-storage drive (`p0` = `0x01`, the same one the firmware uses) — so the user has nothing to copy files onto or click by mistake during the update. The loader re-enumerates in about a second without a drive, as a single-interface device with the serial in its path, and from then on both entry paths look identical. The drive is visible for that second or two, and Windows may flash an AutoPlay or Explorer window; that cannot be prevented. **Hardware-confirmed 2026-10-03**: a loader entered by holding BOOT while plugging in arrived with its drive at 18:09:51 and came back without it, single-interface, at 18:09:52; the update then ran to the end by itself.
- **Protocol**: PICOBOOT over plain WinUSB through P/Invoke, no libusb, no picotool — a 32-byte command (magic `0x431fd10b`, token, command id) on the bulk OUT pipe, data in the command's direction, then a zero-length ack the other way; an error stalls the endpoint and the `IF_RESET` vendor request clears it. Commands used: `EXCLUSIVE_ACCESS`, `EXIT_XIP`, `FLASH_ERASE`, `WRITE`, `READ`, `REBOOT2`, and `GET_INFO` with `SYS_INFO_BOOT_INFO` for the partition booted last (pico-sdk `boot/picoboot.h`; the reply is a word count, the flags answered, then `boot_info_t`, whose third byte is that partition — read back as picotool reads it, on hardware). `REBOOT2` with type `FLASH_UPDATE` (`0x4`) and `p0` = the slot's XIP address is accepted over PICOBOOT.
- **The loader enforces nothing** about where it writes: slot, settings region, partition table, all reachable. Every rule in §23.3 is Service's to enforce.

### 23.3 What to write, and the writer rules

**Reading the flash decides it — the Pod is not asked.** That works for every case, including a Pod that cannot report anything (legacy, already in the loader):

- **No partition table at `0x0`** → the single-image layout: write the partition table (8 KB at `0x0`, carried by Service as a fixed resource — the layout is a contract, `src/Auris.Pod/CLAUDE.md` §9.3), then the image into slot A. This is the one-time migration (`src/Auris.Pod/CLAUDE.md` §10.4).
- **Partition table present** → work out which slot is safe to overwrite. **Corrected 2026-10-03**: this said confirming an image erases the other slot, so the empty slot is the inactive one. The ROM erases the other slot only when the new image is a version downgrade, and six confirms on a real Pod all left both slots holding an image (`src/Auris.Pod/CLAUDE.md` §10.5). In order:
  1. **A slot whose image is unconfirmed** (still flagged TBYB in its `IMAGE_DEF`) is the inactive one, whatever booted last. This catches a Pod that entered the loader straight from a trial image: the last-booted slot is then the trial slot, and the only good image is in the *other* one.
  2. Otherwise **an empty slot** (no `IMAGE_DEF` in its first sector): the other one is the running image, or there is none — slot A when both are empty.
  3. Otherwise, both holding a confirmed image, **the slot that did not boot last.** The loader reports the last-booted partition in its boot info (picotool reads it as "last booted partition"), so Service asks for it rather than infer it from flash content. When the loader cannot say, the update is refused rather than guessed.

  On the Pod both cases happen: of four confirmed updates through Service, one erased the other slot and the rest did not, so rule 3 is the normal case, not the exception. Anything at `0x0` that is neither an image, erased flash nor this exact partition table is refused.

Writer rules, for every slot write:

- **Never the running slot** — that would remove the fallback. The rule above guarantees it.
- **Take only `rp2350-arm-s` UF2 blocks.** pico-sdk 2.x adds an `absolute`-family block at `0x10FFFF00`, inside the Pod's settings region; writing it would erase the journal's last sector. Refuse any image larger than one slot (2040 KB, `src/Auris.Pod/CLAUDE.md` §10.4) or reaching past it.
- **Erase the slot's first sector first and write it last.** It holds the image's `IMAGE_DEF`; with it written last, an interruption anywhere leaves no bootable image in the slot, and the boot ROM comes up in the loader. Written front to back, a half image was started by the boot ROM and the Pod needed the button (`src/Auris.Pod/CLAUDE.md` §10.4).
- **Never write the settings or blob regions**, and erase only the sectors written — never a whole-chip erase.
- **Verify by read-back before the reboot**; on a mismatch stay in the loader and report.
- The image is linked at `0x10000000` whichever slot it goes to; only the write addresses move.

### 23.4 Getting the Pod into the loader: automatic, or through the user

Service decides from what it knows of the Pod:

| The Pod | How it gets into the loader |
|---|---|
| Connected, firmware at or above the first version with the command | Automatically (§23.1 step 2) |
| Connected, firmware below that version (legacy, up to 0.5.0) | Through the user |
| Connected, has the command but sends no ack within a short timeout | Through the user (fallback) |
| Known but not connected (its image never starts) | Through the user, started from Nexus |
| Already in the loader with a known serial (a failed update, or the button pressed) | Nothing to do — continue at step 3; Nexus offers "update / retry" |
| Incompatible session (protocol too old) | Automatically: the command is accepted at any `protocol_version` (root §5.7) |

"The first version with the command" is a constant in Service, so a legacy Pod is recognised from its `FirmwareVersion` (§16.2) without sending a command and waiting for a timeout.

**Through the user**: Service enters a *waiting for the loader* state for that Pod and pushes it to Nexus, which shows the instructions (BOOT + RESET, or hold BOOT while replugging) and a Cancel. Service then waits for a loader arrival (§23.2) **with that Pod's serial**, restarts it without its drive (§23.2), and carries on at step 3 by itself. In this state the Pod's departure as an Auris device is the expected first half of the step, not a disconnect. The wait ends on Cancel, or on a timeout of a few minutes — the update belongs to Service, so closing Nexus does not cancel it, but nobody would see the prompt — returning to the normal state with nothing changed.

**A loader with a serial Service does not know as an Auris Pod is never touched**, in any state: it may be someone's unrelated RP2350 board in BOOTSEL. The known serials are the Pods already in `state.json` (§3.7). A loader for a known Pod that arrives with no update in progress is reported to Nexus, which offers to update it.

Accepted limit, not worked around: a legacy Pod's first update needs the user's hands once and shows no updating screen.

### 23.5 Checking the staged image

Service does not trust the file Nexus staged, even though Nexus has verified the published hash: before the Pod is touched, the UF2 must contain `rp2350-arm-s` blocks only within one slot (§23.3), be a TBYB image, and carry the version Nexus said it is (the version embedded in the image's metadata, compared with the request). A failure is reported and the Pod is left alone.

As built (`Firmware/FirmwareImage.cs`, `PicobinImage.cs`, moved with `PodFlashLayout.cs` to `src/Auris.Contracts/Firmware/` on 2026-10-03 so Auris Nexus reads a local file's version with the same parser, `src/Auris.Nexus/CLAUDE.md` §11): the blocks must also be contiguous from `0x10000000`, which every real UF2 is. The version is the program version string the Pod build declares as binary info (`pico_set_program_version`, from `pod_version.h`). Its header sits at `0x124` in Auris's build, past the first 256 bytes where pico-sdk's own comment says to look, so the parser searches the image's first 4 KB and requires both of the header's markers. A bad image is refused by `update-firmware` itself, before any update starts.

### 23.6 State while updating

The Pod disappears as an Auris device for the duration, and the loader arrives in its place. Neither may surface as a disconnect. Two new Pod states (§6.2): *waiting for the loader* (§23.4) and *updating* — from the Pod's ack, or from the loader's arrival on the manual path, until the new image handshakes or the update fails. The paired AudioLink is suspended as for any Pod that is not live. Each wait of an update has its own timeout (Dev-Release tunables, §3.8.1): the ack (2 s), the user (5 min), and the restart (30 s, which also bounds the loader appearing after an ack). The write itself is bounded by WinUSB's 10 s pipe timeout per transfer. A Pod with an update running, or a known Pod in its loader, is kept in the registry while absent even with nothing saved, so it is never announced as removed half way (§6.2).

### 23.7 Open

- ~~The staging folder `%ProgramData%\Auris\firmware\` and its ACL~~ — **provisioned by Auris Setup since 2026-10-03** (§10.5). Service still reads whatever path it is given; the folder is where Nexus puts it.
- "Known Pod" (§23.4) is implemented as a Pod in the registry: saved in `state.json`, or present this session. A loader of a Pod seen only this session and then pruned is ignored like an unknown one.

### 23.8 Implementation (built 2026-10-03)

Decided with the user before building: the pipe contract, the version check through binary info, three Dev-Release timeouts, and the staging folder left to Setup.

- **Contract** (`Auris.Contracts`):
  - `update-firmware --serial S --path P --version X.Y.Z` and `cancel-firmware-update --serial S` (§15.4);
  - the `firmware-update-changed` event, carrying a `FirmwareUpdateInfo` (phase, version, percent, error);
  - three new `PodStatus` values (§6.2).
- **Pure logic, unit-tested against a fake loader holding a full 16 MB flash** whose programming ANDs bits as real NOR does (`tests/Auris.Service.Tests/Firmware/`):
  - `FirmwareImage` (§23.5);
  - `SlotPlanner` (§23.3 rules);
  - `SlotWriter` (writer rules, plus a guard refusing any erase or write outside the image area below `0x800000`). On the single-image layout it writes the partition table **first**, before anything in slot A, so the old image loses its `IMAGE_DEF` before its body is touched;
  - `FirmwareUpdateRun` (the whole update as a state machine, signalled by the Orchestrator, reporting through the mailbox).
- **Native**:
  - `PicobootDevice` (overlapped WinUSB, one command at a time; `IF_RESET` after an error);
  - `LoaderWatcher` (a `CmDeviceInterfaceMonitor` on the loader's GUID; never opens a loader);
  - `LoaderDeviceResolver` (serial from the instance IDs, through the parent for a composite loader).
- **Orchestration**:
  - `FirmwareUpdateManager`, Orchestrator-thread only like Pairing Manager;
  - `PodEntry.UpdatePhase` and `InLoader`;
  - `PodLink.TrySendEnterLoader`, sent at any protocol version once a Handshake arrived;
  - the ack reported as `PodLoaderAcknowledged`;
  - an incompatible Pod's firmware version read from the pinned Handshake bytes, which is how a legacy Pod is told apart. It was dropped before.
- **The partition table** is `Firmware/pod-partition-table.bin`, an embedded copy of the `pt.bin` the Pod build emits. Refresh it when `src/Auris.Pod/pt.json` changes.
- **Dev-Release diagnostics** (§15.4): `enter-loader` and `inspect-loader`.

**Hardware, 2026-10-03, against the Pod with firmware 0.6.0 and a development Service**, each update through the pipe:
1. By command plus the one-time migration from the single-image layout (partition table, then slot A): ack within 0.4 s, done in ~9 s.
2. Into slot B, because it was empty.
3. Into slot A, because it was empty: the ROM had erased it this time.
4. From `in-loader` (`enter-loader`, then the update with no command needed), into slot B because "slot A booted last". `inspect-loader`'s boot info matched picotool's.
5. Through the user: started while the Pod was unplugged (`waiting-for-loader`), BOOT held while plugging in, the drive hidden in a second, done by itself.

Every one came back as 0.6.0, paired, and reported `done`. Two bugs the unit tests had not caught were found this way: the binary-info header position (§23.5), and the reply's first phase for a Pod already in its loader.
