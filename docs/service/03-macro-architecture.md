# 3. Macro-Architecture

The service is organized as a set of macro-blocks, each with a well-defined responsibility and an explicit **singleton** or **multiple** cardinality. The **Orchestrator is the single hub**: every other block communicates only with it, never directly with each other (no peer-to-peer wiring between blocks).

## 3.1 Orchestrator — *singleton*

The sole owner of configuration and the current Pod↔Audio mapping ([root §4.2](../../CLAUDE.md), [§4.3](../../CLAUDE.md)). Externally it is a single serialized message hub; internally it is decomposed into cooperating sub-modules (plain classes invoked in sequence within the same serial processing loop — not separate concurrency-relevant actors):

- **Device Registry** — owns two sibling top-level collections, `Pods` (keyed by serial number) and `Audios` (keyed by a Service-generated identity GUID, [§17](17-audio-endpoint-identity.md) — not the raw Core Audio endpoint ID, which churns across reconnects). Populated from persisted config at bootstrap and from Watcher discovery events, the latter resolved against persisted entries via [§17](17-audio-endpoint-identity.md)'s match cascade before being applied. Exposes direct, autonomous access to individual PodLink/AudioLink instances, independent of whether an AurisPair exists (needed for orphan-device queries, and for the developer commands that address a Pod rather than a pair — injection and tunable overrides, [§15.4](15-implementation.md)).
- **Pairing Manager** — the factory and tracker for `AurisPair` instances. Creates an AurisPair by cross-referencing an already-existing Pod and an already-existing Audio entry in the Device Registry; destroys/suspends an AurisPair when disassociated or when a side disappears. Does not create or own Pod/Audio entries themselves. Has no knowledge of UI Pipe Sessions or the pipe.
- **Association Arbiter** — isolated decision logic for conflicts, used by Pairing Manager and Command Router before a change is committed. **Endpoint exclusivity is a fixed rule, not an option**: an audio endpoint is associated with at most one Pod at a time (several Pods driving one card has no real use and only invites conflicting control). The reverse — one Pod driving a *bundle* of mirrored cards — is a possible future feature, deliberately not built now; see §3.13.
- **Command Router** — receives a parsed command (from a UI Pipe Session, via the Orchestrator's mailbox) and resolves its target: Device Registry (direct Pod/Audio-scoped query or developer command), Pairing Manager (association commands), a specific AurisPair (coordinated runtime commands), or Settings Manager (`get-setting`/`set-setting` — §3.8, forwarded, not owned). Performs no authorization of any kind ([§10.2](10-security.md)): what it can route is what this build declared ([§18.1](18-release-variants.md)).
- **Event Publisher** — decides what to broadcast to connected clients (via UI Pipe Registry) and what to persist (via Persistence Manager) from a given state change.

## 3.2 USB Watcher — *singleton*

Pure discovery, one direction only: Watcher → Orchestrator. Uses `CM_Register_Notification` (Configuration Manager API) for USB device interface arrival/removal — event-driven, no message loop required (works in a Windows Service, unlike `WM_DEVICECHANGE`). On arrival, it is also responsible for opening the WinUSB handle and constructing the concrete `WinUsbPodTransport`, which it hands to the Orchestrator alongside the discovered serial number as part of the discovery event (see [§9](09-debug-bridge.md) for how this generalizes to the debug bridge). It does not know about pairing, persistence, or business rules.

**Two registrations, not one (added 2026-09-21).** Alongside the interface-class notification above, each opened Pod gets a second `CM_Register_Notification` of type `CM_NOTIFY_FILTER_TYPE_DEVICEHANDLE`, on that Pod's own handle (`DeviceHandleNotification`). It answers a question only the handle's owner can: when something asks to remove or **disable** the device, Windows asks each process holding a handle whether it will let go, and a process that never answers leaves Windows no way to revoke the handle — so it falls back to telling the user to reboot. That is what "Disable device" in Device Manager did to Auris before this existed; an ordinary unplug never asks, because the device is already gone.

Three consequences shape the code, and all three are why this is not simply "handle another event":

- **The answer is given by closing, inside the callback.** A PnP callback blocks the removal until it returns, so `WinUsbPodTransport.CloseForQueryRemove` is synchronous and bounded — cancel outstanding I/O, close both handles, return `ERROR_SUCCESS`. It does not wait for the drain. A transfer still completing comes back as `ERROR_OPERATION_ABORTED` or `ERROR_INVALID_HANDLE`, which the transport already reads as closed, so the read loop ends and the session tears down on its own thread exactly as it would for any other disconnect ([§15.2](15-implementation.md)'s "a transport that closes on its own is treated as a departure").
- **The registration must never unregister itself.** `CM_Unregister_Notification` waits for running callbacks, so calling it from inside one deadlocks. Disposal belongs to `WinUsbPodTransport.DisposeAsync`, which runs on a teardown thread. This is also why the transport now distinguishes *closed* from *disposed*: a query-remove closes the handles from a thread that cannot finish the job, and the ordinary teardown still has to run afterwards.
- **A vetoed removal has to be reopened by us.** If someone else vetoes after we have already let go, the interface never goes away — so no arrival is ever reported and, without acting, the Pod would stay dead until physically replugged, which is worse than the reboot prompt this replaces. `CM_NOTIFY_ACTION_DEVICEQUERYREMOVEFAILED` therefore posts an *arrival* for that path. Every lifecycle event goes through the same serialized queue as ordinary arrivals and removals, so one can never overtake the other.

**A transfer's own cancellation must not touch a closed handle (fixed 2026-10-01).** After a query-remove the device handle is disposed while the session's read may still be pending; when the session then tears down and cancels that read's token, `CancelIoEx`'s `SafeHandle` overload threw `ObjectDisposedException` out of the token's callback, into the teardown. `Transfer.Cancel` now skips the call once the transport is closed — closing already completed everything outstanding — and tolerates a close landing between check and call. Found by `WinUsbTransportRaceTests`, which drives the transport over `IWinUsbPipes` (`Discovery/Usb/WinUsbPipes.cs`), the seam holding exactly its native calls; the real implementation is those calls moved unchanged.

Registration is **best-effort**: a refusal is logged and the Pod works normally, minus this behaviour. The logic is covered by tests through the `IUsbPodDeviceHandle` seam (`UsbDeviceLifecycle`); the native half was **verified against a real Pod on 2026-09-22** via Device Manager Disable/Enable — clean release, no veto, no restart prompt ([§22](22-first-real-pod-run.md)). The vetoed branch remains unprovoked ([§14](14-open-items.md)).

## 3.3 Audio Watcher — *singleton*

Pure discovery, one direction only: Watcher → Orchestrator. Subscribes to `IMMNotificationClient` for system-wide endpoint add/remove — **not** for volume/mute changes on a specific endpoint, which is a separate concern (§3.5). Reports endpoint presence changes only, scoped to `DEVICE_STATE_ACTIVE` endpoints (an unplugged/disabled endpoint is simply not reported — mirrors how USB Watcher treats an absent Pod; a *persisted* Audio entity's own absence handling is a Device Registry/[§6.1](06-entity-lifecycle.md) concern, not the Watcher's). Each arrival carries the endpoint's raw Core Audio ID plus identity metadata (hardware instance ID, Container ID, Flow, FriendlyName) for Device Registry to resolve against persisted entries ([§17](17-audio-endpoint-identity.md)) — the Watcher itself has no opinion on identity or pairing, same as USB Watcher (§3.2).

Also relays `OnPropertyValueChanged` for the name properties as a refreshed report of **any** known endpoint, paired or not — this rides on the same system-wide `IMMNotificationClient` registration above, not a new per-endpoint subscription. Device Registry uses it to refresh the display names and the persisted identity snapshot ([§17.4](17-audio-endpoint-identity.md)); names never affect recognition ([§17.2](17-audio-endpoint-identity.md)). For a currently-paired endpoint, the same event is also what re-triggers `AudioName` ([§16.4](16-pod-protocol.md)).

## 3.4 PodLink — *multiple, one per known Pod*

Owns bidirectional communication with one physical (or simulated, [§9](09-debug-bridge.md)) Pod and caches that device's last-known state. Exists **independently of pairing** — a connected-but-unassociated Pod still has a live PodLink, because it must be visible in Nexus and on Windows regardless of association state. Its live session activates purely from its own connectivity + protocol-compatibility handshake ([root §5.6](../root/05-interoperability.md)) — activation does **not** depend on whether it is paired ("anche se celibe"). Depends on `IPodTransport` (abstract) rather than WinUSB directly, so the same class is used whether backed by a real USB transport or the debug bridge's transport ([§9](09-debug-bridge.md)). Exposes its state to both its AurisPair (if any) and directly to the Orchestrator.

"Bidirectional" is a transport-level fact, not a symmetric protocol contract: `StateSync` flowing in (Service→Pod) is receive-only for the Pod, and a volume/mute event flowing out (Pod→Service) must only ever originate from genuine user touch — never as a reaction to an inbound `StateSync`. This is a hard invariant, detailed in §3.6 where the echo-suppression mechanism depends on it holding.

**Handshake initiation (decided)**: Service always initiates — it sends `HandshakeRequest` the moment it obtains a fresh transport for a Pod, whether that transport came from a live USB-arrival discovery event or from bootstrap enumeration ([§7](07-startup.md)). Because USB Watcher (§3.2) hands PodLink a newly opened transport uniformly in both cases, this single rule covers "a Pod plugged in while Service is running" and "a Pod already connected before Service started" without a separate code path for either — the Pod itself never has to decide whether to (re-)handshake, it only ever answers. See [§16.2](16-pod-protocol.md) for the exact wire messages and the compatibility-check outcome (`HandshakeRejected`).

## 3.5 AudioLink — *multiple, one per associated Audio endpoint*

Owns manipulation of one specific audio entity (`IAudioEndpointVolume` get/set) — identified by its Service-generated audio ID ([§17.1](17-audio-endpoint-identity.md)) and opened on whichever raw endpoint that ID currently resolves to — and owns the per-endpoint change-notification registration (`RegisterControlChangeNotify`) — this is the "single card variation" listener, deliberately separate from Audio Watcher's system-wide discovery (§3.3). Unlike PodLink, its live subscription activates only when the pairing is **fully operational** ("a coppia perfettamente funzionante": an AurisPair exists AND the paired PodLink is connected/live) — there is no reason to hold a live Windows subscription open for a card whose Pod isn't there to consume the event. Not instantiated for every system audio device — only for endpoints that are part of an active pairing. Exposes its state to both its AurisPair and directly to the Orchestrator.

**Scope of control (v1, matching [root §2](../../CLAUDE.md)'s "identical behaviour regardless of device type")**: master volume (scalar 0.0–1.0, what Windows' own slider shows) and mute of one endpoint, Render and Capture alike. Out of scope: per-channel volume, app/session volume (`ISimpleAudioVolume`), metering, and default-device-role tracking — an association is always to one fixed endpoint, never "whatever Windows currently calls default".

## 3.6 AurisPair — *multiple, one per active pairing*

A relationship/wiring layer over a pre-existing PodLink and a pre-existing AudioLink — it does **not** create or own them (Device Registry does). Named `AurisPair` (not the bare `Pair`) to avoid clashing with the many `Pair`-named types already common in .NET/BCL/third-party code. Created and destroyed only by Pairing Manager. Owns:
- A **direct internal channel** between its PodLink and AudioLink for real-time actuation (touch on Pod → set volume on the card; card volume changed → update Pod display) — this hot path does not round-trip through the Orchestrator's mailbox for every tick, both for latency and to avoid flooding the hub with high-frequency human-interaction-scale events.
- Governance of that channel remains with the Orchestrator: only the Orchestrator (via Pairing Manager) can create, destroy, or reconfigure an AurisPair. The AurisPair still reports resulting state changes upward to the Orchestrator asynchronously (non-blocking relative to actuation) for caching, broadcast, and persistence-relevance decisions.
- Deriving the composite operational state sent down to the Pod via `StateSync` ([root §5.3](../root/05-interoperability.md)) — see [§6.5](06-entity-lifecycle.md).
- **Echo suppression during Pod-driven edits** (see below) — the other reason the hot-path channel must live here rather than anywhere else: this component is the only one that sees both directions of the loop.

**Echo suppression during Pod-driven edits.** Dragging the Pod's own on-device slider samples touch input into a rapid stream of outgoing volume/mute-change messages. Naively actuating each one on the audio endpoint would trigger Windows' own change-notification callback just as fast, which AudioLink would otherwise turn straight back into a `StateSync` down to the Pod — visibly fighting the finger still dragging it. AurisPair owns a small per-pairing gating state machine to prevent this:

- Normally (no Pod-driven edit in progress), Windows-side changes flow straight through: AudioLink → AurisPair → `StateSync` to PodLink, exactly as otherwise described.
- The Pod firmware brackets *any* user-driven change explicitly — a continuous slider drag and a single discrete mute tap alike, uniformly, so there is one mechanism instead of two: `ChangeStart` (Pod→Service), one or more ordinary volume/mute-changed messages while the interaction continues, then `ChangeEnd`. See [§16.1](16-pod-protocol.md)/[§16.3](16-pod-protocol.md) for the exact wire messages.
- On `ChangeStart`, AurisPair still actuates every incoming change on the real audio endpoint in real time (the device must track the finger live) but **suppresses only the resulting AudioLink→Pod feedback** for the duration — actuation is never throttled, only the echo is. The one refinement (2026-10-01, [§4](04-concurrency.md) "Backpressure"): when volume values pile up in the mailbox faster than the endpoint takes them, only the newest queued one is written. That is not throttling — with no backlog every value is written, and a value with a newer one already waiting behind it is stale; the Pod's own mirror keeps the newest value for the same reason. Skipped values are still traced, at frame level, as superseded ([§20](20-trace-stream.md)).
- Suppression lifts on `ChangeEnd`, or — for robustness against a lost `ChangeEnd` frame (dropped USB packet, Pod reset mid-drag) — on a **sliding timeout measured from the last state packet received** (`change-timeout-ms`, §3.8.1), not a fixed deadline from `ChangeStart`, so a slow, deliberate drag isn't cut off early. **The timeout path sends the authoritative `StateSync` too**, exactly as a real `ChangeEnd` does (stated explicitly 2026-09-19; it was previously only implied by "suppression lifts"). Closing the bracket silently would leave the Pod stale from a frame Service already knows is lost, and would push recovery onto the Pod's own slower resync wait ([§16.6](16-pod-protocol.md)) when this side could close it sooner.
- The moment suppression lifts (either path), AurisPair sends exactly one authoritative `StateSync`, read from AudioLink's current (real, settled) value — reconciling any drift between what the Pod displayed live and what Windows actually ended up with. Accepted tradeoff: a genuinely external, concurrent change on the same endpoint (another app, Windows' own mixer) during the gesture window only becomes visible to the Pod at this final resync, not immediately — distinguishing "echo of our own actuation" from "an unrelated concurrent change" would require fragile correlation logic Core Audio doesn't support natively, so the whole window is suppressed rather than attempting that.
- A command arriving via the pipe (Nexus/PowerShell) for the same Pod while a change is in progress needs no special handling: its effect is actuated immediately like any other write, its confirmation is subject to the same suppression as everything else, and the final resync reflects the true merged outcome regardless of who caused it.
- A stray `ChangeEnd` with no matching `ChangeStart` (duplicate, reordering) is a harmless no-op, consistent with the general soft-error handling for malformed/out-of-sequence input ([§10.4](10-security.md)).
- Scoped per AurisPair — a bracketed change on one Pod's slider never affects any other pairing.

Uses two Pod→Service message types in the v1 control-channel catalog — see [§16.1](16-pod-protocol.md) for the full catalog.

**Hard invariant, not just a mechanism detail**: `StateSync` (Service→Pod) is receive-only from the Pod's perspective — the Pod applies it to its own display and nothing more. The Pod emits an outgoing volume/mute event **only** as a direct result of genuine user touch input, never as a reaction to having received or rendered a `StateSync`. This is non-negotiable: relax it even slightly and the echo loop this whole mechanism exists to prevent simply reforms one level up. Bilateral: written on the firmware side in [pod §2.7](../pod/02-usb-transport.md) and hardware-confirmed 2026-09-19 (the Pod answered ~20 unsolicited `StateSync` messages with nothing).

## 3.7 Persistence Manager — *singleton*

Client(Orchestrator)/Server(Persistence Manager) relationship — called only by the Orchestrator, which is already serialized, so Persistence Manager needs no concurrency logic of its own. Reads/writes `%ProgramData%\Auris\state.json` ([root §4.4](../../CLAUDE.md)) atomically (temp file + rename). Persists only associations, custom names, and profile-like settings — **never** live hardware state (volume/mute level), which is always reconstructed from hardware at reconnect ([root §5.5](../root/05-interoperability.md)).

**Schema versioning (decided).** `SchemaVersion` is a `Major.Minor` pair, not a flat integer, because these two kinds of change carry genuinely different risk and are handled by different owners:
- **Minor bump — additive only, self-healed by Service at ordinary startup.** A new optional field or entity type, defaulted when absent. No explicit migration code: a lenient deserializer (ignore unknown fields, default missing ones) handles it. Because minor bumps are *defined* as additive-only, this is also forward-compatible for free — an older Service reading a newer-minor file (e.g. after a downgrade) just ignores fields it doesn't recognize rather than erroring.
- **Major bump — breaking change, owned by the installer.** A field renamed, restructured, or repurposed (e.g. the audio-bundle future feature, §3.13, would need one — the association target would change from "one endpoint ID" to "one endpoint ID or one bundle ID"). Migration is a one-time, install-moment operation performed by Auris Setup (mechanism deliberately undesigned until the first major bump, [setup §10](../setup/10-open-items.md); until then every change stays additive), not by Service's own startup path — it already runs elevated, and it already knows "this is an upgrade" for free, unlike Service's own ordinary restart path which must not re-run migration logic on every boot.
- **Fail-fast/quarantine remains the fallback** for what neither tier covers: a corrupt file, or a major-version file encountered directly by Service without a successful installer migration having run first (dev/manual deployment with no installer involved, or a failed migration step). Service refuses to start with an explicit error rather than guessing.

This is deliberately more elaborate than the wire protocol's flat, exact-match `protocol_version` ([root §5.6](../root/05-interoperability.md)) — that version reconciles two independently-updated external parties (PC software and Pod firmware) where a wrong compatibility guess risks real hardware misbehavior, so conservative-by-default is correct there. `state.json`'s version only ever describes one program reading its own past output on the same machine, a lower-risk and more mechanically tractable problem that doesn't call for the same conservatism.

## 3.8 Settings Manager — *singleton*

Owns Auris Service's own operational configuration — the runtime settings catalog in §3.8.1, growing as the service grows. Distinct in concern and lifecycle from Persistence Manager (§3.7): Persistence Manager owns *what the service has learned/decided at runtime* (Pod/Audio/Pair mappings), Settings Manager owns *how the service itself should behave*. **Not install-time-only**: any setting must be readable and changeable at runtime via the same command surface Nexus/PowerShell already use ([§5](05-command-surface.md)) — e.g. `get-setting --key log-verbosity`, `set-setting --key log-verbosity --value debug` — not just editable by hand at install time. Backed by its own file, `%ProgramData%\Auris\settings.json`, kept separate from `state.json` precisely because the two have different write patterns and different owners of intent. Gets the same restrictive write ACL as `state.json` ([§10.5](10-security.md)), so the file cannot be edited around the command surface. Over the command surface itself there is no per-setting gate: elevation was removed entirely on 2026-09-21 ([§10.2](10-security.md)), and a setting that should not be in a normal user's hands is simply not declared outside a Dev-Release build ([§18.1](18-release-variants.md)) rather than declared-and-refused.

Because settings can now be changed by concurrent commands from multiple connections (Nexus + PowerShell at once, same concern as [§4](04-concurrency.md)), Settings Manager gets its **own serialized mailbox**, same as Persistence Manager's caller and every AurisPair — single owner per invariant ([§4](04-concurrency.md)) applies here too, it just happens to be a different owner than the Orchestrator.

Two distinct relationships, not a contradiction:
- **As a command target**: Command Router (§3.1) is a Client of Settings Manager (Server) for `get-setting`/`set-setting` commands arriving on the pipe — exactly the same Client/Server shape already used for Persistence Manager. Orchestrator dispatches to it but does not own its state.
- **As a passive configuration source**: internal consumers that just need a current value (the logging subsystem at startup, for instance) can depend on Settings Manager directly via DI, without going through the pipe/Orchestrator machinery at all.

This does not violate the "Orchestrator is the single hub" principle (§3) for *business/device* state ([root §4.2](../../CLAUDE.md)) — Settings Manager's state is service configuration, a different domain, and Orchestrator only ever forwards to it, never owns it.

A command-driven change (via `set-setting`) is applied and persisted by Settings Manager itself, which then raises an **in-process notification** immediately — no `FileSystemWatcher` needed for this path, since the write originates inside the same process. A `FileSystemWatcher` would only matter for detecting an out-of-band manual edit to `settings.json` while the service is running (bypassing the sanctioned command surface entirely). **Not supported (decided 2026-10-01).** Only an administrator can edit the file ([§10.5](10-security.md)), so a hand edit is a deliberate admin act, and it takes effect on the next Service start, the same contract as the deployment tier (§3.8.1). A watcher would have to tell Settings Manager's own atomic writes apart from foreign ones, debounce `FileSystemWatcher`'s repeated and premature events with a timer ([root §4.1](../../CLAUDE.md)), and decide what a half-written or invalid edit means, all for a path a restart already serves. **Rule: stop the Service before editing `settings.json` by hand.** An edit made while it runs is not merely deferred: the next `set-setting` or `reset-setting` rewrites the whole file from the in-memory settings and silently discards it. Auris Setup already follows this rule, writing the console-session choice at install rather than under a running Service.

### 3.8.1 Configuration Tiers and Settings Catalog

Everything configurable belongs to exactly one tier:

| Tier | Where | Changed by | Takes effect |
|---|---|---|---|
| **Runtime settings** | `settings.json`, owned by Settings Manager | `set-setting` / `reset-setting` over the pipe (Nexus or PowerShell) | Live, unless a setting says otherwise |
| **Deployment configuration** | `appsettings.json` next to the binary | An administrator editing the file | Service restart |
| **Constants** | Code | A code change | Next build |

Runtime settings — **implemented (2026-09-14)**, `SettingsManager.Definitions`:

| Key | Category | Default | Build | Notes |
|---|---|---|---|---|
| `log-verbosity` | Logging | `information` | all | Minimum level of the rotating file log. **Mirrored** with Auris Nexus ([root §5.2](../root/05-interoperability.md)): key, levels, default and wording come from `Auris.Contracts` `LoggingSettings`, shared with Nexus, which shows it as one row and writes both |
| `log-retention-days` | Logging | `14` | all | **Age, in days**, after which a log file is deleted (`retainedFileTimeLimit`) — until 2026-09-23 this was passed as a *file count* despite its name, and Serilog's own 31-file default is now disabled explicitly so size-rolled files never count against it. Serilog's file sink cannot change this live, so a change rebuilds the whole pipeline (`LogFileSinkBinder`, swapped into `Serilog.Log.Logger`). Mirrored like `log-verbosity` |
| `log-max-file-size-mb` | Logging | `10` | **dev only**, `IsDeveloperTool` | Roll to a new file when reached (`rollOnFileSizeLimit` — without it, until 2026-09-23, reaching the limit **stopped the log until midnight**); same live-rebuild note as above. Mirrored |
| `event-log-verbosity` | Logging | `warning` | **dev only**, `IsDeveloperTool` | Threshold for the Windows Event Log channel ([§11](11-logging.md)); a change rebuilds the whole pipeline like the rows above. Has no effect while the source isn't registered. Service-only (Nexus has no Event Log channel) |
| `change-timeout-ms` | Developer | `1500` | **dev only** | Sliding timeout of echo suppression (§3.6); `AurisPair` reads it live (a `Func<TimeSpan>`, not a captured value) so a change applies the next time the bracket timer is (re-)armed. One of Service's own calibrations ([§18.2](18-release-variants.md)): the value exists in `ServiceSettings` in every build and the default is what a normal installation runs on — it is the *definition*, and therefore the ability to read or change it over the pipe, that lives inside `#if AURIS_DEV_TOOLS` |
| `require-active-console-session` | Developer | `true` | **dev only** | Security control of [§10.1](10-security.md); `ActiveConsoleSessionAuthorizer` reads `ISettingsManager.Current` live, per connection, **in every build**. A normal installation has the value chosen once by Auris Setup (single-user / multi-user) and no pipe path to change it; only a dev build carries the definition that makes it live-toggleable ([§10.2](10-security.md)) |

**Developer tunables (2026-09-24, backlog D3).** Besides the rows above, a dev build declares more `Developer` settings, each a former constant whose default is the old value (`ServiceSettings`), from a full sweep of protocol and architectural magic values on 2026-09-24 (user's rule: every such value is a Dev-Release tunable, never a user setting; static array sizes and wire-format constants stay constants):
- **Shutdown:** the four SCM phase hints of [§8](08-shutdown.md).
- **Pipe sessions:** the per-session queue capacity, the close timeout and the command line limit (`pipe-max-line-bytes`). Only Service enforces a line limit; Nexus reads replies unbounded, so the limit is not mirrored.
- **Pods and USB:** the Pod send-queue capacity, the Pod detach drain and the WinUSB close drain.
- **Diagnostics:** the `list-rejected` capacity.
- **Audio:** the hardware-lineage depth ([§17.3](17-audio-endpoint-identity.md)).
- **Debug bridge:** the preamble timeout, only in `AURIS_DEBUG_BRIDGE` builds.
- **Firmware update (2026-10-03, [§23](23-pod-firmware-update.md)):** `firmware-loader-ack-timeout-ms` (2000, how long a Pod has to answer `EnterLoader`), `firmware-loader-wait-timeout-s` (300, how long an update waits for the user's BOOT + RESET) and `firmware-restart-timeout-s` (30, from the reboot into the new image until it handshakes; also bounds the loader appearing after an ack). Scope `PodService`; read when an update starts.

The host's own shutdown cap cannot be one of them, because the host reads it before `settings.json` is loaded. It is deployment configuration instead (`Auris:ShutdownTimeout`), raised from 15 s to 20 s so it covers the 17 s the hints add up to.

**Restart-required settings read the startup snapshot.** `ISettingsManager.Startup` holds the settings as loaded at start and is never replaced; `Current` holds what is saved. A capacity, the line limit and the lineage depth are read from `Startup`, so a change never reaches a running component; everything else is read from `Current` at the moment of use and applies live. `get-setting` reports a restart-required setting whose two differ with `RunningValue` ([root §5.2](../root/05-interoperability.md)).

**Categories (2026-09-24):** a developer setting that belongs to a user topic stays in that topic's category, flagged `IsDeveloperTool` (the two Logging rows); one with no user topic goes to `Developer` (the last two). The `Protocol` and `Security` categories those two used to have were removed from `SettingCategory` ([root §5.2](../root/05-interoperability.md)).

**Scopes (2026-09-24, backlog D4):** every `Developer` setting carries a `SettingScope` ([root §5.2](../root/05-interoperability.md)), which Nexus uses as its sub-heading. `Service`: the four `shutdown-*` budgets, `audio-lineage-depth`, `rejected-devices-capacity` (Service's own diagnostics buffer — Nexus only reads it through `list-rejected`). `PodService`: `change-timeout-ms`, `pod-send-queue-capacity`, `pod-detach-drain-ms`, `usb-close-drain-ms`, `debug-bridge-preamble-timeout-ms`. `NexusService`: `require-active-console-session`, `pipe-session-queue-capacity`, `pipe-session-close-timeout-ms`, `pipe-max-line-bytes`. Settings outside `Developer` carry none.

Every setting is self-describing over the pipe (`SettingInfo`, [root §5.2](../root/05-interoperability.md)) — key, current value, **default** (always `Read(new ServiceSettings())`, one source of truth: the record's own property initializers, never duplicated in the definition), description, **category** and **owner** ([root §5.2](../root/05-interoperability.md) — every setting Service returns is `Owner: Service`), **type** (`string`/`number`/`choice`) with its constraint (allowed values or min/max), requires-restart (the capacities, the line limit and the lineage depth above) with `RunningValue` while a restart is pending — so a client builds its settings UI from this instead of hard-coding anything. `reset-setting --key K` restores the default through the same validated apply path.

A dev-only setting is still absent from the catalog a normal release returns — there is no privilege flag. `SettingInfo.IsDeveloperTool` (added 2026-09-23) and `Scope` (2026-09-24) are display facts only ([root §5.2](../root/05-interoperability.md)), not access controls.

**A definition is the write path, not the value.** Both dev-only rows above are read normally in every build — `AurisPair` reads `change-timeout-ms` live, `ActiveConsoleSessionAuthorizer` reads `require-active-console-session` per connection. What `#if AURIS_DEV_TOOLS` removes is the entry in `SettingsManager.Definitions`, and with it `get-setting`/`set-setting`/`reset-setting` for that key. So a value can still be **set at install time by writing `settings.json`** and then be immutable for the life of that installation, which is exactly what [§10.2](10-security.md) wants for the security control. `settings.json`'s own ACL ([§10.5](10-security.md)) is what makes that a boundary rather than an inconvenience: it is admin-write-only, so the pipe was the only route a normal user ever had.

Per-Pod values are **not** settings and are not in this catalog — they belong to one Pod rather than to Service's behaviour, and have their own shape and commands ([§19](19-per-pod-overrides.md)).

Deployment configuration (deliberately **not** runtime-changeable): pipe name (changing it live would drop every client and move a security boundary), data directory, handshake timeout, shutdown timeout, simulation switch.

Constants: maximum pipe line length, control-frame size, mailbox capacities.

Pod-facing preferences (brightness, theme, …) are not service settings; they belong to the future Pod configuration payloads carried on the data channel ([root §5.3](../root/05-interoperability.md)).

**Values that must agree across components** (none is computed from another at runtime; keep them in step by hand):
1. Protocol version, frame size, header, volume scale and alias length — generated for both sides from one schema ([root §5.4](../root/05-interoperability.md)).
2. Frame size 64 = the Pod's endpoint max packet (one frame per packet); raising it means new endpoints or the Bulk channel.
3. VID/PID, serial length limit, device-interface GUID and endpoint addresses: `PodIdentity.cs` ↔ the Pod's `usb_descriptors` (hand-duplicated; a mismatch is silent — the Pod binds WinUSB and is never discovered).
4. Pod tunable defaults and range: `tunables.c` ↔ `PodTunables.cs` (a copy, reported only — [§19.1](19-per-pod-overrides.md)).
5. The WinUSB handshake timeout (3 s, deployment config) must exceed the Pod's reply latency.
6. `change-timeout-ms` (1500) vs the Pod's resync wait (2000): a calibration guideline, never enforced ([§18.2](18-release-variants.md)).
7. Pipe name and `MaxLineBytes`: Nexus and Service; Service's 64 KiB pipe buffers must hold one line.
8. The service name `AurisService`: Nexus, Service and Setup.
9. The host shutdown cap (`Auris:ShutdownTimeout`, 20 s) must cover the sum of the four shutdown phase hints (17 s).
10. On the Pod, a flash commit and display init must stay under its 1500 ms watchdog window.

## 3.9 Pipe Listener — *singleton, factory only*

Pure accept loop on the named pipe ([root §5.2](../root/05-interoperability.md)). On each new connection, constructs a UI Pipe Session and registers it with the UI Pipe Registry, then immediately resumes listening. Has no knowledge of Pods, Audio, or Pairs — symmetric in role to USB/Audio Watchers (discovery-only), but for UI-facing clients instead of hardware.

## 3.10 UI Pipe Session — *multiple, one per connected client*

One instance per client connected to the pipe (Auris Nexus, and/or one or more manual PowerShell sessions connected simultaneously — [root §5.2](../root/05-interoperability.md) corrected wording). Each owns:
- Its own inbound reader loop, parsing command lines via the shared stateless Command Parser ([§5](05-command-surface.md)).
- Its own outbound queue (a dedicated `Channel<string>`), so a slow or stuck client cannot block any other connection or the Orchestrator.

Inbound parsed commands go **directly** to the Orchestrator's mailbox (with a reply channel) — not proxied through UI Pipe Registry, which exists only for the outbound/broadcast direction.

## 3.11 UI Pipe Registry — *singleton*

Client(Orchestrator)/Server(UI Pipe Registry) relationship, symmetric to Persistence Manager. Maintains the registry of active UI Pipe Sessions and their negotiated output mode (text vs. structured/JSON+events — [§5](05-command-surface.md)). The Orchestrator calls into it to broadcast a state-change event to every interested connection; it handles the fan-out mechanics without the Orchestrator needing to know transport details.

## 3.12 Inter-Block Relationship Summary

Redundant with §3.1–§3.11 on purpose: the relationships in one scannable place. (Kept as a table, never an ASCII diagram — a text drawing drifted out of sync with the prose once.)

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

## 3.13 Future Extension: Audio Bundles (not planned for now)

One Pod controlling several cards kept in sync (an "audio bundle") is a legitimate future feature, deliberately not built and not speculatively prepared in code. Recorded here so its shape is not re-derived later. Renamed from "Audio Group" to "Audio Bundle" (2026-09-14) — reads better for audio and avoids overloading "group" with the Windows security-group sense already used elsewhere in this doc ([§10.2](10-security.md)).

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

## 3.14 Future Extension: Selective Change-Bracket Suppression (not planned for now)

Surfaced while planning the real Core Audio backend (2026-09-13). Core Audio's `EventContext` GUID (passed to `SetMasterVolumeLevelScalar`/`SetMute`, read back on `OnNotify`) could in principle let Service distinguish its own write from an external one during a change bracket (§3.6) more precisely than the current time-window. It is threaded through as inert plumbing now — generated per outbound write, captured on notify, exposed alongside `AudioState` — so the Core Audio interop layer never needs revisiting for this later, but no suppression logic reads it yet, and none is planned now:

- The gap isn't the GUID itself — it's that `ChangeStart`/`ChangeEnd` ([§16.3](16-pod-protocol.md)) deliberately carry no *kind* of change (drag vs. tap, volume vs. mute), by design (§3.6: "brackets any Pod-originated change... uniformly"). Without that, Service has no way to know, while a bracket is open, whether letting an unrelated mute-change reach the Pod mid-drag would help (a mute icon doesn't visually fight a slider position) or hurt.
- Building this properly needs a wire-level `Kind` field on the bracket messages — a protocol change, not just a Service-side one — plus per-property (not just per-pairing) suppression state.
- Effort estimate and shape: comparable to Audio Bundles (§3.13) in that it's a real, boundable feature, not speculative — parked here so its shape isn't re-derived later.

## 3.15 Re-Pairing a Live Pod: Clearing the Old Association's Residue

Implemented 2026-09-21 at the user's direction, after the hazard was reproduced in a test that failed before the fix and passes after it. Re-pointing a live Pod at another endpoint (`pair` on an already-paired Pod) tears down one `AurisPair` and builds another, and the Pod is not consulted about the moment that happens. It can be mid-gesture, and frames it already sent for the old endpoint are in flight. Two problems follow, and each needs its own half of the answer.

**Half one — the Pod is told it is paired with nothing, first.** Before the new pair exists, Service pushes a `StateSync` with `Flags: None`. It is sent from `PairingManager.PairAsync` in the window after the old pair is disposed and before the new one is constructed, so nothing can race it with a contradicting sync. Three things follow that nothing else achieves:

- The Pod hides its controls instead of displaying the old card's volume while already driving the new one.
- The Pod **force-closes any open bracket** ([pod §2.7](../pod/02-usb-transport.md)'s availability-lost path: it emits its own `ChangeEnd` and swallows Core 1's remaining deltas), rather than carrying a bracket across a change of endpoint.
- Because that bracket is then closed, the new endpoint's values **land on arrival**. Sent while a bracket was still open they would be filtered out as a mid-gesture echo ([§16.6](16-pod-protocol.md)), leaving the Pod showing the wrong card until a `ResyncRequest` recovered it.

The full wire sequence on a re-pair is therefore `StateSync{None}` → `AudioName{new}` → `StateSync{Paired|AudioAvailable, new values}`. The middle frame's ordering before the state is [§16.4](16-pod-protocol.md)'s existing rule, unchanged. A *first* pairing sends no `None` frame, because the Pod is already orphaned and has been told so.

**Half two — Service swallows what was already in flight.** The `None` frame cannot recall a frame the Pod sent microseconds earlier; those still arrive, and by then the new pair may be operational. A new pair that replaces a previous association therefore starts **swallowing input**, and drops everything until the Pod shows a bracket boundary:

- A `ChangeStart` ends the swallow and is honoured — a genuinely new gesture, and the first frame that can only belong to this association.
- A `ChangeEnd` ends the swallow and is dropped: it is the Pod's own force-close of the old bracket, which this pair never saw opened.
- Anything else in between — the drag's remaining `VolumeChanged`/`MuteToggled` — is dropped and logged at debug.

Keyed on a bracket boundary rather than a timer deliberately: it is the same rule the Pod applies to its own residue on both of its session boundaries ([pod §2.7](../pod/02-usb-transport.md)), it needs no wire change and no clock, and it cannot mis-fire on a slow gesture the way a duration would. `ResyncRequest` ([§16.6](16-pod-protocol.md)) is answered throughout, before the swallow is consulted — it asks for truth rather than delivering stale intent, and the honest answer is the new endpoint's state.

**Only a replacement swallows.** A first-ever pairing has no residue, and unbracketed input stays honoured there, which keeps Virtual Pod's deliberately out-of-order REPL input ([§9.1](09-debug-bridge.md)) working as specified. A Pod *reconnect* is not this case either: the pair object survives, and both sides already clear their own state at a transport boundary.
