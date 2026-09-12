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

- **Device Registry** — owns two sibling top-level collections, `Pods` (keyed by serial number) and `Audios` (keyed by endpoint ID). Populated from persisted config at bootstrap and from Watcher discovery events. Exposes direct, autonomous access to individual PodLink/AudioLink instances, independent of whether an AurisPair exists (needed for orphan-device queries and privileged debug commands).
- **Pairing Manager** — the factory and tracker for `AurisPair` instances. Creates an AurisPair by cross-referencing an already-existing Pod and an already-existing Audio entry in the Device Registry; destroys/suspends an AurisPair when disassociated or when a side disappears. Does not create or own Pod/Audio entries themselves. Has no knowledge of UI Pipe Sessions or the pipe.
- **Association Arbiter** — isolated decision logic for conflicts, used by Pairing Manager and Command Router before a change is committed. **Endpoint exclusivity is a fixed rule, not an option**: an audio endpoint is associated with at most one Pod at a time (several Pods driving one card has no real use and only invites conflicting control). The reverse — one Pod driving a *group* of mirrored cards — is a possible future feature, deliberately not built now; see §3.13.
- **Command Router** — receives a parsed command (from a UI Pipe Session, via the Orchestrator's mailbox) and resolves its target: Device Registry (direct Pod/Audio-scoped query or debug command), Pairing Manager (association commands), a specific AurisPair (coordinated runtime commands), or Settings Manager (`get-setting`/`set-setting` — §3.8, forwarded, not owned). Performs the privileged-command elevation check (§10.2) at this point.
- **Event Publisher** — decides what to broadcast to connected clients (via UI Pipe Registry) and what to persist (via Persistence Manager) from a given state change.

### 3.2 USB Watcher — *singleton*

Pure discovery, one direction only: Watcher → Orchestrator. Uses `CM_Register_Notification` (Configuration Manager API) for USB device interface arrival/removal — event-driven, no message loop required (works in a Windows Service, unlike `WM_DEVICECHANGE`). On arrival, it is also responsible for opening the WinUSB handle and constructing the concrete `WinUsbPodTransport`, which it hands to the Orchestrator alongside the discovered serial number as part of the discovery event (see §9 for how this generalizes to the debug bridge). It does not know about pairing, persistence, or business rules.

### 3.3 Audio Watcher — *singleton*

Pure discovery, one direction only: Watcher → Orchestrator. Subscribes to `IMMNotificationClient` for system-wide endpoint add/remove — **not** for volume/mute changes on a specific endpoint, which is a separate concern (§3.5). Reports endpoint presence changes only.

### 3.4 PodLink — *multiple, one per known Pod*

Owns bidirectional communication with one physical (or simulated, §9) Pod and caches that device's last-known state. Exists **independently of pairing** — a connected-but-unassociated Pod still has a live PodLink, because it must be visible in Nexus and on Windows regardless of association state. Its live session activates purely from its own connectivity + protocol-compatibility handshake (root §5.6) — activation does **not** depend on whether it is paired ("anche se celibe"). Depends on `IPodTransport` (abstract) rather than WinUSB directly, so the same class is used whether backed by a real USB transport or the debug bridge's transport (§9). Exposes its state to both its AurisPair (if any) and directly to the Orchestrator.

"Bidirectional" is a transport-level fact, not a symmetric protocol contract: `StateSync` flowing in (Service→Pod) is receive-only for the Pod, and a volume/mute event flowing out (Pod→Service) must only ever originate from genuine user touch — never as a reaction to an inbound `StateSync`. This is a hard invariant, detailed in §3.6 where the echo-suppression mechanism depends on it holding.

### 3.5 AudioLink — *multiple, one per associated Audio endpoint*

Owns manipulation of one specific audio endpoint (`IAudioEndpointVolume` get/set) and owns the per-endpoint change-notification registration (`RegisterControlChangeNotify`) — this is the "single card variation" listener, deliberately separate from Audio Watcher's system-wide discovery (§3.3). Unlike PodLink, its live subscription activates only when the pairing is **fully operational** ("a coppia perfettamente funzionante": an AurisPair exists AND the paired PodLink is connected/live) — there is no reason to hold a live Windows subscription open for a card whose Pod isn't there to consume the event. Not instantiated for every system audio device — only for endpoints that are part of an active pairing. Exposes its state to both its AurisPair and directly to the Orchestrator.

### 3.6 AurisPair — *multiple, one per active pairing*

A relationship/wiring layer over a pre-existing PodLink and a pre-existing AudioLink — it does **not** create or own them (Device Registry does). Named `AurisPair` (not the bare `Pair`) to avoid clashing with the many `Pair`-named types already common in .NET/BCL/third-party code. Created and destroyed only by Pairing Manager. Owns:
- A **direct internal channel** between its PodLink and AudioLink for real-time actuation (touch on Pod → set volume on the card; card volume changed → update Pod display) — this hot path does not round-trip through the Orchestrator's mailbox for every tick, both for latency and to avoid flooding the hub with high-frequency human-interaction-scale events.
- Governance of that channel remains with the Orchestrator: only the Orchestrator (via Pairing Manager) can create, destroy, or reconfigure an AurisPair. The AurisPair still reports resulting state changes upward to the Orchestrator asynchronously (non-blocking relative to actuation) for caching, broadcast, and persistence-relevance decisions.
- Deriving the composite operational state sent down to the Pod via `StateSync` (root §5.3) — see §6.5.
- **Echo suppression during Pod-driven edits** (see below) — the other reason the hot-path channel must live here rather than anywhere else: this component is the only one that sees both directions of the loop.

**Echo suppression during Pod-driven edits.** Dragging the Pod's own on-device slider samples touch input into a rapid stream of outgoing volume/mute-change messages. Naively actuating each one on the audio endpoint would trigger Windows' own change-notification callback just as fast, which AudioLink would otherwise turn straight back into a `StateSync` down to the Pod — visibly fighting the finger still dragging it. AurisPair owns a small per-pairing gating state machine to prevent this:

- Normally (no Pod-driven edit in progress), Windows-side changes flow straight through: AudioLink → AurisPair → `StateSync` to PodLink, exactly as otherwise described.
- The Pod firmware brackets a user-driven gesture explicitly: a `GestureStart` message (Pod→Service, working name), one or more ordinary volume/mute-changed messages while the touch/drag continues, then `GestureEnd` (working name).
- On `GestureStart`, AurisPair still actuates every incoming change on the real audio endpoint in real time (the device must track the finger live) but **suppresses only the resulting AudioLink→Pod feedback** for the duration — actuation is never throttled, only the echo is.
- Suppression lifts on `GestureEnd`, or — for robustness against a lost `GestureEnd` frame (dropped USB packet, Pod reset mid-drag) — on a **sliding timeout measured from the last state packet received**, not a fixed deadline from `GestureStart`, so a slow, deliberate drag isn't cut off early.
- The moment suppression lifts (either path), AurisPair sends exactly one authoritative `StateSync`, read from AudioLink's current (real, settled) value — reconciling any drift between what the Pod displayed live and what Windows actually ended up with. Accepted tradeoff: a genuinely external, concurrent change on the same endpoint (another app, Windows' own mixer) during the gesture window only becomes visible to the Pod at this final resync, not immediately — distinguishing "echo of our own actuation" from "an unrelated concurrent change" would require fragile correlation logic Core Audio doesn't support natively, so the whole window is suppressed rather than attempting that.
- A command arriving via the pipe (Nexus/PowerShell) for the same Pod while a gesture is in progress needs no special handling: its effect is actuated immediately like any other write, its confirmation is subject to the same suppression as everything else, and the final resync reflects the true merged outcome regardless of who caused it.
- A stray `GestureEnd` with no matching `GestureStart` (duplicate, reordering) is a harmless no-op, consistent with the general soft-error handling for malformed/out-of-sequence input (§10.4).
- Scoped per AurisPair — a gesture on one Pod's slider never affects any other pairing.

Requires two new Pod→Service message types in the v1 control-channel catalog (root §5.3).

**Hard invariant, not just a mechanism detail**: `StateSync` (Service→Pod) is receive-only from the Pod's perspective — the Pod applies it to its own display and nothing more. The Pod emits an outgoing volume/mute event **only** as a direct result of genuine user touch input, never as a reaction to having received or rendered a `StateSync`. This is non-negotiable: relax it even slightly and the echo loop this whole mechanism exists to prevent simply reforms one level up. It is bilateral with Auris Pod's own doc once it exists (root §8 permits direct sibling references for genuinely bilateral contracts, same as the USB protocol itself) — must be written there explicitly, not left implicit in firmware behavior.

### 3.7 Persistence Manager — *singleton*

Client(Orchestrator)/Server(Persistence Manager) relationship — called only by the Orchestrator, which is already serialized, so Persistence Manager needs no concurrency logic of its own. Reads/writes `%ProgramData%\Auris\state.json` (root §4.4) atomically (temp file + rename). Persists only associations, custom names, and profile-like settings — **never** live hardware state (volume/mute level), which is always reconstructed from hardware at reconnect (root §5.5).

### 3.8 Settings Manager — *singleton*

Owns Auris Service's own operational configuration — the runtime settings catalog in §3.8.1, growing as the service grows. Distinct in concern and lifecycle from Persistence Manager (§3.7): Persistence Manager owns *what the service has learned/decided at runtime* (Pod/Audio/Pair mappings), Settings Manager owns *how the service itself should behave*. **Not install-time-only**: any setting must be readable and changeable at runtime via the same command surface Nexus/PowerShell already use (§5) — e.g. `get-setting --key log-verbosity`, `set-setting --key log-verbosity --value debug` — not just editable by hand at install time. Backed by its own file, `%ProgramData%\Auris\settings.json`, kept separate from `state.json` precisely because the two have different write patterns and different owners of intent. Gets the same restrictive write ACL as `state.json` (§10.5) — some settings (anything touching pipe/ACL behavior, for instance) are themselves security-relevant and must not be editable by a non-admin regular user. **Elevation is declared per setting**: each setting carries its own "requires elevation" flag, enforced by Command Router with the same per-invocation check as other privileged commands (§10.2).

Because settings can now be changed by concurrent commands from multiple connections (Nexus + PowerShell at once, same concern as §4), Settings Manager gets its **own serialized mailbox**, same as Persistence Manager's caller and every AurisPair — single owner per invariant (§4) applies here too, it just happens to be a different owner than the Orchestrator.

Two distinct relationships, not a contradiction:
- **As a command target**: Command Router (§3.1) is a Client of Settings Manager (Server) for `get-setting`/`set-setting` commands arriving on the pipe — exactly the same Client/Server shape already used for Persistence Manager. Orchestrator dispatches to it but does not own its state.
- **As a passive configuration source**: internal consumers that just need a current value (the logging subsystem at startup, for instance) can depend on Settings Manager directly via DI, without going through the pipe/Orchestrator machinery at all.

This does not violate the "Orchestrator is the single hub" principle (§3) for *business/device* state (root §4.2) — Settings Manager's state is service configuration, a different domain, and Orchestrator only ever forwards to it, never owns it.

A command-driven change (via `set-setting`) is applied and persisted by Settings Manager itself, which then raises an **in-process notification** immediately — no `FileSystemWatcher` needed for this path, since the write originates inside the same process. A `FileSystemWatcher` would only matter for detecting an out-of-band manual edit to `settings.json` while the service is running (bypassing the sanctioned command surface entirely) — a secondary scenario, not yet decided whether it's worth supporting at all (§14).

#### 3.8.1 Configuration Tiers and Settings Catalog

Everything configurable belongs to exactly one tier:

| Tier | Where | Changed by | Takes effect |
|---|---|---|---|
| **Runtime settings** | `settings.json`, owned by Settings Manager | `set-setting` / `reset-setting` over the pipe (Nexus or PowerShell) | Live, unless a setting says otherwise |
| **Deployment configuration** | `appsettings.json` next to the binary | An administrator editing the file | Service restart |
| **Constants** | Code | A code change | Next build |

Runtime settings:

| Key | Default | Requires elevation | Notes |
|---|---|---|---|
| `log-verbosity` | `information` | no | Minimum level of the rotating file log |
| `log-retention-days` | `14` | no | Serilog's file sink cannot change this live, so a change rebuilds the logger |
| `log-max-file-size-mb` | `10` | no | Roll to a new file when exceeded; same live-apply note as above |
| `event-log-verbosity` | `warning` | no | Threshold for the Windows Event Log channel (§11) |
| `gesture-timeout-ms` | `1500` | no | Sliding timeout of echo suppression (§3.6); applies to the next gesture |
| `require-active-console-session` | `true` | **yes** | Security control of §10.1 |

Every setting is self-describing — key, current value, default, type, allowed values or range, requires-elevation, live vs. restart — so Nexus builds its UI from that metadata instead of hard-coding it. `reset-setting --key K` restores a default.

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

### 3.13 Future Extension: Audio Groups (not planned for now)

One Pod controlling several cards kept in sync ("mirror group") is a legitimate future feature, deliberately not built and not speculatively prepared in code. Recorded here so its shape is not re-derived later:

- **Where it fits**: an `AudioGroup` implements the same endpoint-control abstraction a single AudioLink uses, presenting N real endpoints to AurisPair as one virtual card. AurisPair, the echo-suppression mechanism (§3.6) and the Pod protocol stay unchanged; pairing a Pod with a group looks exactly like pairing it with a card.
- **What it would change**: the association in `state.json` would reference a group instead of a single endpoint — a normal schema-version migration (§3.7), not a redesign.
- **Why it is not trivial** (the decisions to make before building it):
  - *What "equal" means*: the same volume scalar on two devices is not the same loudness, because each device maps it to a different dB range — mirror the scalar or the dB value?
  - *Initial reconciliation*: when a group is formed with cards at different levels, which one wins.
  - *N-way echo loops*: a change on card A written to B and C must not be mirrored back. Unlike the single-card case (§3.6), a time-window suppression is not enough; the Core Audio event-context GUID (passed to `SetMasterVolumeLevelScalar` and returned in the change notification) becomes necessary to distinguish Auris' own writes from external changes.
  - *Partial availability*: whether a group with one card absent is operational, degraded, or suspended.
- **Effort estimate**: roughly comparable to AurisPair itself, most of it in the policy decisions above and their tests.

## 4. Concurrency Model

**Principle: single owner per invariant.** Every piece of mutable state has exactly one serialized owner (a `System.Threading.Channels.Channel<T>`-backed mailbox); anything that could conflict with that state is routed through that owner's mailbox and nowhere else. This replaces scattered locks with message-passing, eliminating multi-lock-ordering deadlock risk by construction.

- **Per-AurisPair mailbox**: any command targeting a specific Pod/pairing (mute, volume, association changes for that Pod) is serialized through that AurisPair's (or orphan Pod's) own mailbox. Two connections racing to associate the same Pod to two different cards resolve deterministically — first-come-first-served, both callers get a synchronous, truthful response for what happened when *their* command ran, and the final state is broadcast to everyone via UI Pipe Registry so no one is left with a stale assumption.
- **Cross-Pod conflicts** (e.g. two different Pods claiming the same audio card, rejected by the exclusivity rule — §3.1) must go through the Orchestrator (Pairing Manager + Association Arbiter), the only shared arbiter, never resolved unilaterally by a single AurisPair.
- **Per-connection outbound queue**: isolates slow/stuck clients from each other and from the Orchestrator (§3.10).
- **Elevation checks are per-invocation, not per-connection**: a single long-lived connection may issue both normal and privileged commands; each privileged command is individually checked at the point of invocation (§10.2), so mixed-privilege usage on one connection is safe by construction.
- **Settings Manager's own mailbox** (§3.8) serializes concurrent `set-setting` commands the same way an AurisPair's mailbox serializes commands targeting one Pod — a different owner, same principle.
- Backpressure/overflow policy for an individual mailbox (e.g. a malfunctioning Pod flooding events) is deferred — considered encapsulated within AurisPair's internal implementation and not an architecture-level concern (§14).

### 4.1 Data Structures and Reference Semantics

- **Keyed lookups use `Dictionary`/`ConcurrentDictionary`, never a linear scan.** Device Registry's `Pods` (by serial) and `Audios` (by endpoint ID — §3.1), UI Pipe Registry's active sessions (by connection ID — §3.11), and any other collection that's looked up by identity rather than iterated in full must be a keyed dictionary, giving deterministic O(1) average lookup instead of scanning a list.
- **Pure membership checks use `HashSet<T>`** — e.g. Association Arbiter (§3.1) checking "is this endpoint ID already claimed by some AurisPair" is a set-membership question, not a search.
- **Hold and hand out references to the actual live objects, not copies.** A PodLink/AudioLink/AurisPair instance exists exactly once in memory; Device Registry, an AurisPair, and the Orchestrator's direct-access path (§3.1) all point at the *same* instance rather than each keeping their own snapshot — there is exactly one place state can drift out of sync with itself: nowhere.
- **Caveat that matters more than the rule above**: this only applies *within* the owning component's own thread of execution. The moment data crosses a mailbox boundary (§4) — enqueued as a message for a different single-owner actor to process — it must be either an **immutable value** (a record/snapshot, e.g. the data behind a `list-pods` response) or an explicit one-way handoff of a reference nobody else will touch again, never a mutable reference two mailboxes might both write to concurrently. Sharing a live mutable reference *across* owners would quietly reintroduce the exact races the single-owner-per-invariant principle exists to prevent — "reference over copy" is about avoiding needless duplication within one owner, not about bypassing ownership boundaries.
- **Avoid unnecessary allocation on hot paths** — the AurisPair actuation loop during a drag gesture (§3.6) fires at UI-sampling rates; prefer structs/pooled buffers over allocating a new object per frame there, in a way that would matter far less on a `list-pods`-style cold path.
- Prefer immutable/record types for anything handed out as a query result or event payload (a `list-pods` response row, a broadcast event body) — a caller holding one should never see it mutate underneath it.

### 4.2 Multithreading: Where It Buys Throughput, Where It Breaks Correctness

Real parallelism matters here — but only **across** independent owners, never **within** one. Multithreading and single-owner-per-invariant (§4) are not in tension: the mailbox model is exactly what makes safe parallelism cheap, because each owner already runs on its own task and nothing else touches its state.

- **Where it already pays off by construction**: N Pods scale by running N AurisPairs' processing concurrently on the thread pool — a burst of activity on one Pod never delays another. Every UI Pipe Session's reader/writer runs independently, so one slow client never delays the rest (§3.10). The three independent bootstrap reads (Persistence Manager, USB Watcher, Audio Watcher — §7) run in parallel because they have nothing to contend over until the Orchestrator's single reconciliation step. None of this needs new work — it falls out of the mailbox-per-owner design already in place.
- **Where it must never be introduced**: inside a single owner's serialized stream. The echo-suppression state machine (§3.6) depends on `GestureStart`/state/`GestureEnd` being processed in strict arrival order for one AurisPair; Command Router's per-invocation elevation check (§10.2) depends on commands being handled one at a time per target; Association Arbiter's conflict resolution (§4) depends on requests for the same resource being serialized. Parallelizing *inside* any of these would silently reintroduce the exact races §4 exists to prevent — this is a hard boundary, not a tuning knob.
- **Blocking I/O inside a mailbox is a hidden bottleneck, not a performance win**: a synchronous file write in Persistence Manager, or a synchronous WinUSB call in PodLink's real transport, ties up that owner's processing thread for the duration — during which nothing else queued in that same mailbox can proceed. These must be genuinely asynchronous (true overlapped I/O — e.g. binding the WinUSB device handle to the thread pool via `ThreadPoolBoundHandle` rather than a blocking call wrapped in `Task.Run`, which only hides the blocking, it doesn't remove it), so a slow disk or a slow USB round-trip for one Pod never stalls processing for anything else.
- **Don't parallelize speculatively.** The Orchestrator hub was deliberately kept single-threaded because real traffic here is human-interaction scale, not high-frequency (§3) — introducing parallelism there preemptively would trade away the simplicity of "one hub, no locks" for a performance problem that doesn't exist yet. If profiling against real usage ever proves otherwise, that's the trigger to revisit it — not a guess made now.

## 5. Command Surface (Pipe Protocol Shape)

Corrects an ambiguity in the root document (§4.3, §5.2 — now fixed there too): **there is no separate CLI executable or module of any kind.** The named pipe *is* the entire command surface. Manual/ad hoc use means connecting directly to that same pipe (e.g. a raw PowerShell session using `System.IO.Pipes`) — not a different mechanism from what Auris Nexus uses, only a different usage pattern (one-off connection vs. Nexus's persistent one).

- **Syntax**: familiar verb-first command-line style, parsed **server-side** by Auris Service (the client never needs its own parser) — e.g. `list-pods`, `set-name --serial ABC123 --name "Mic Ufficio"`, `force-mute --serial ABC123` (privileged), `get-setting --key log-verbosity`, `set-setting --key log-verbosity --value debug` (§3.8). Modeled after `git`/`netsh`/PowerShell cmdlet conventions.
- **Output modes**: human-readable text by default (key-value blocks, for manual PowerShell use) and a structured/JSON mode for Auris Nexus. Selection:
  - **Connection mode** — `mode --output <text|json>` switches the connection persistently. It is the only thing that decides whether the connection receives pushed `event` lines and in which format. A per-command flag alone could never express that, since events are not replies to any command — which is why the mode is a property of the connection.
  - **Per-command override** — any command may carry `--output <text|json>` to get that single response in the other format (e.g. a one-off `list-pods --output json` piped to `ConvertFrom-Json`). It never affects events.
  - `--output` is a **reserved global option**: the UI Pipe Session consumes and strips it before routing, so no command may declare an option with that name.
  - A request sent as a JSON envelope is always answered with a JSON envelope, whatever the connection mode.
- **Framing**: one message per line (newline-delimited), JSON payload in structured mode. A `type` discriminant (`request`/`response`/`event`) distinguishes an unsolicited push from a command response on the same persistent connection — resolves the root document's §9 open item about pipe wire framing. Only connections in structured mode ever receive `event` lines; a plain manual session doing one command and closing never sees them.
- **Connection lifetime**: a pipe connection is a stream, not per-command request/response — no negotiation happens per command. It stays open until the client disposes it, the client process exits (the OS closes its handles), or the service closes it. Both usage patterns are first-class: persistent (Nexus; required to receive events) and one-shot (open, one command, close — roughly a millisecond locally, fine for scripts).
- **Parser implementation**: **hand-rolled**, with a **declared option schema per command** (name, required/optional, type, allowed values or range). The parser validates against the declaration, rejects unknown options (a typo such as `--serail` must be reported, not silently ignored), and `help <verb>` is generated from the same declaration. `System.CommandLine` was considered and rejected: it is built around a process's own argv, console output and exit codes, while here output goes to a pipe in text or JSON, commands are routed into mailboxes, and each carries a privilege flag — it would contribute only a tokenizer for a tiny grammar. Parsing stays isolated, so revisiting this if the grammar ever grows (subcommands) remains cheap.
- Multiple simultaneous connections are supported by design (Auris Nexus + one or more manual PowerShell sessions at once) — see §3.8–§3.10 for how the transport layer handles this.

**Command catalog policy**: this document deliberately does **not** try to enumerate the full set of accepted commands upfront — it would be stale the moment the next feature lands. The syntax convention above (verb-first, `--flag value`, established CLI idiom) is what's fixed; the catalog itself grows incrementally, one entry at a time, as each command is actually implemented. Whoever implements a new command adds it to this document (or wherever the catalog ends up living, e.g. a dedicated reference file if the list grows large enough to warrant splitting it out) in the same change — documentation and implementation move together, not documentation-first speculation. Examples given elsewhere in this document (`list-pods`, `set-name`, `get-setting`, etc.) are illustrations of the syntax shape, not a claim that they exist yet.

## 6. Entity Lifecycle and State Model

### 6.1 Persistence Trigger Rule

A Pod or Audio entity starts as **live/ephemeral** — it simply reflects what is currently physically present (from Watcher discovery or bootstrap enumeration) and disappears from the registry the moment it's no longer present. The moment it acquires **any attribute saved to configuration** (an association, a custom name, etc.) it becomes **persisted**: it survives disconnection/absence (shown with the appropriate disconnected/absent state) and is removed from the registry only by explicit user deletion. An entity never touched by configuration simply vanishes when no longer present — there is nothing to remember.

### 6.2 Pod States

- Connected, compatible, orphan (unpaired) — "celibe"
- Connected, incompatible firmware (root §5.6)
- Connected, paired, audio available ("a regime")
- **Connected, paired, audio disconnected** — pairing exists but the associated Audio entity is currently absent; volume/mute controls must not be shown on the Pod's own screen or presented as live-controllable in Nexus, since there is no live counterpart with known current values.
- Connected, warning (malformed/inconsistent data received — §10.4)
- Disconnected but known (persisted per §6.1)
- Removed (explicitly deleted by the user)

### 6.3 Audio States

- Present, orphan/idle (system-wide discovery only, no live subscription)
- Present, paired, "a regime" (live subscription active — see §6.4)
- Absent, paired (persisted per §6.1 — the pairing exists, the card is disconnected)
- Absent, unpaired — not tracked at all (nothing persisted, nothing to show)

### 6.4 Activation Asymmetry

PodLink's live session activates from its own connectivity + compatibility check alone, independent of pairing. AudioLink's live Windows event subscription activates only once the full chain is operational: an AurisPair exists **and** its PodLink is connected/live. This is intentional, not an oversight — there is no consumer for a card's live events if its Pod isn't there.

### 6.5 Protocol Implication (flagged, not yet designed)

Because of the "paired but audio disconnected" state (§6.2), the `StateSync` message (root §5.3 v1 message set) needs an explicit audio-availability flag, not just volume/mute values — the Pod cannot otherwise distinguish "no update because nothing changed" from "no live counterpart exists at all." Exact field belongs in the `tools/protocol-gen/` schema (root §5.4) when that is formalized. The AurisPair computes and sends this composite state once formed; for an orphan Pod (no AurisPair yet), the Orchestrator (via its direct/autonomous access to PodLink, §3.1) sends the initial "you are orphaned" state right after handshake.

## 7. Startup Sequence

0. **Single-instance guard**, before the host is even built. The resources that must never be shared are the data directory (`state.json`, `settings.json`, logs) and the Pods' USB devices — not the pipe name, which is only a configuration value. So the guard is an **exclusive lock on a lock file inside the data directory**, held for the whole process lifetime and released by the OS if the process dies. If it cannot be acquired, the service logs an explicit error and exits with a **non-zero exit code** — no hosted service starts, nothing touches the data directory, and the Service Control Manager sees a failure rather than a clean stop. The pipe's `FirstPipeInstance` check remains as a secondary guard whose error states exactly what it means (pipe name already owned by another process) instead of guessing. Because the lock is scoped to the data directory, a development instance with its own data directory and pipe name may run alongside the installed service.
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

## 9. Testability and the Debug Bridge

- Interface + real/mock implementation pattern applied consistently across handlers for coherence, but the one that actually matters is the Pod/USB boundary — audio interop and the pipe-based command surface (PowerShell itself) are comparatively easy to exercise already.
- **`IPodTransport`** (open/read/write/close) and an **`IPodDiscoverySource`** interface (raises `PodDiscovered(serial, IPodTransport)` / loss events) are the abstraction boundary. **PodLink itself has exactly one implementation** — it never knows or cares whether its transport is real or simulated; only the transport differs.
- Two concrete discovery sources implement `IPodDiscoverySource`:
  - `UsbPodDiscovery` (real hardware, §3.2) — always present.
  - `DebugPipePodDiscovery` — wraps an incoming connection on a **dedicated second named pipe** in a `DebugPipePodTransport`, reads the Handshake to learn the (fake) serial, and raises the exact same discovery event. Supports multiple simultaneous connections, each representing a different simulated Pod (enabling real multi-Pod testing without hardware).
- No component downstream ever checks "is this fake" — the knowledge lives entirely in which discovery source produced the event, decided once at startup composition (DI registration), not at runtime. The Orchestrator subscribes to "all registered `IPodDiscoverySource` instances," so it doesn't even need to know how many exist.
- **`DebugPipePodDiscovery` and everything that depends on it is excluded at compile time** in Release builds via a dedicated conditional-compilation symbol (tentatively `AURIS_DEBUG_BRIDGE`, distinct from the generic `DEBUG` symbol, so that ordinary debugging doesn't automatically also open the simulator) — not a runtime flag, so the code and its attack surface literally do not exist in a Release binary.
- The debug pipe's own ACL is restricted to the same user that started the service (§10.3).
- **Virtual Pod** — the companion interactive tool under `tools/debug/` (per root §6, "isolated debug/test mini-projects") that connects to the debug pipe and speaks the real control-channel protocol using the same generated `Auris.Contracts` types real firmware would use. Starts as a console tool; floated as a possible future GUI (mirroring the Pod's own on-device controls — mute area, arc slider) specifically to exercise and eyeball real-time behavior (e.g. slider dragging) rather than only scripted/typed input. Lets Pod-handling logic be developed and tested before firmware exists, matching the root document's Service→Pod→Nexus development order.
- In-process fake implementations of `IPodTransport`/`IPodDiscoverySource` (no real pipe, direct method calls) additionally cover fast, deterministic automated/unit tests — complementary to, not a replacement for, Virtual Pod (which exercises the real frame encode/decode path).

## 10. Security

**Threat model**: no network exposure by design (the pipe is local-only; explicitly denying remote/network access on it is defense in depth, not the primary control). Primary risk is **other local, non-admin processes/users on the same machine**, and malformed/malicious data arriving from a Pod (or, in debug builds, a debug-bridge client). An attacker who already has local Administrator rights is out of scope — normal Windows security boundary, not something addressed at the application level.

### 10.1 Named Pipe Access Control

Explicit `PipeSecurity`/DACL, never the default. Two layers, both applied:
- DACL restricts connection to the `INTERACTIVE` logon-type group (coarse filter).
- An explicit per-connection runtime check compares the connecting client's session ID against `WTSGetActiveConsoleSessionId()`, rejecting connections from a non-active session — otherwise, on a machine with Fast User Switching or multiple RDP sessions, a backgrounded user's session could still control a device the active user is using.

### 10.2 Privileged Command Elevation

Per-invocation (not per-connection) impersonation via `NamedPipeServerStream.RunAsClient(...)`, checking membership in the local **Administrators** group (`WindowsPrincipal.IsInRole(WindowsBuiltInRole.Administrator)`) on the impersonated token — no dedicated "Auris Admins" group, plain local Administrators is sufficient.

### 10.3 Debug Bridge Hardening

Compile-time exclusion in Release (§9) is the primary control. In debug builds, the debug pipe's ACL is additionally restricted to the same user account that started the service, so another local account on a shared dev machine cannot inject fake Pod frames into someone else's debug session.

### 10.4 Input Validation and Fault Isolation

- Command parser: bounded line length; a parsing/execution fault stays scoped to the originating UI Pipe Session (structured `try`/`finally` ensures cleanup and deregistration from UI Pipe Registry regardless of outcome) and never propagates to the rest of the service. A dedicated supervising component for this is deferred (§14) — language-level structured concurrency may already be sufficient.
- USB/debug frame parsing: validate frame length and `protocol_version` before trusting content. A malformed frame from a given Pod is a soft error scoped to that Pod's PodLink — it results in disconnection or a "warning" state (§6.2) for that Pod only, never a crash affecting other Pods or the service as a whole.

### 10.5 Persistence and Log File Protection

`%ProgramData%\Auris` ACLs are differentiated by subfolder/file:
- Configuration/state (`state.json`) and service settings (`settings.json`, §3.8): write restricted to the service account and Administrators; regular interactive users get no write access, preventing config tampering that bypasses the pipe's own authorization entirely.
- Logs (`logs\`): read granted to regular interactive users (so Auris Nexus, running unprivileged, can read them directly — §11), write restricted to the service.

### 10.6 Accepted Residual Risk

USB serial-number spoofing (a custom device presenting an already-known serial) requires physical access to the machine to plug in a device — treated as out of scope for v1; an attacker with physical USB access already has bigger problems to exploit than this.

### 10.7 Service Account

Auris Service runs with **least privilege, never as an administrator or LocalSystem**, unless a feature is proven to need more — in which case that is revisited explicitly, not assumed. The chosen identity is a **virtual service account**, `NT SERVICE\AurisService`: no password to manage, and a per-service SID that the installer can grant exactly the access it needs.

What each feature needs under that account:
- **Named pipe server and caller impersonation** (§10.1, §10.2): requires `SeImpersonatePrivilege`, which service accounts hold by default.
- **`%ProgramData%\Auris`**: the installer creates it and grants write access to the service SID (§10.5).
- **Windows Event Log** (§11): the event source is registered once at install time; writing afterwards needs no elevation.
- **WinUSB device access**: expected to work — non-admin user-mode code can open WinUSB devices (browser WebUSB relies on it). **To verify** during the WinUSB backend work.
- **Core Audio endpoint volume/mute from a service**: expected to work, endpoint volume being machine-wide. **To verify** during the Core Audio backend work.

Installing/registering the service requires administrator rights once; running it does not.

## 11. Logging and Diagnostics

- **Interface**: `Microsoft.Extensions.Logging` (`ILogger<T>`), injected via DI into every macro-block — call sites stay agnostic of the concrete backend.
- **Backend**: Serilog — mature, standard in the .NET ecosystem, and supports both channels below through one call site routed by level/sink, with no custom routing code needed.
- **Two channels, different purposes, no overlap:**
  - **Windows Event Log** for significant, low-frequency, high-signal events (connection rejected, elevation denied, service start/stop, Pod transitioned to incompatible/warning). Natively queryable via `Get-WinEvent` from PowerShell — no custom query/filter code needed in Auris Service, consistent with reusing native tooling instead of building bespoke interfaces (§5).
  - **Rotating file logs** under `%ProgramData%\Auris\logs\` for verbose diagnostic tracing (every command, internal state transitions) — too high-volume for Event Log. Opened with explicit file-sharing (`FileShare.Read`/`ReadWrite`) so Auris Nexus (or any tool) can read/tail the file directly while the service keeps writing to it — avoids needing a "read logs" command on the pipe protocol entirely (§10.5 for the ACL that makes this possible for an unprivileged reader).
- Deliberately **no log-query command in the command surface** — logs are diagnostic data, not device state, and native tools (`Get-WinEvent`, `Get-Content -Tail`, `Select-String`) already do this well; adding a bespoke query/filter/pagination layer would be scope creep.
- Rotation/retention thresholds and both channels' verbosity are runtime settings (`log-verbosity`, `log-retention-days`, `log-max-file-size-mb`, `event-log-verbosity` — §3.8.1).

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

`GestureStart`/`GestureEnd` remain explicitly "working names" (§3.6, §14) — that's a wire-protocol naming question to settle jointly with `tools/protocol-gen/` schema work and Auris Pod's own doc, not part of this internal-class naming pass.

## 13. Corrections Made to the Root Document

This session found and fixed a real ambiguity in the root `CLAUDE.md`, recorded here for traceability:
- §4.3 and §5.2 previously implied a separate CLI executable/module distinct from "the pipe." Both were corrected: there is exactly one named pipe, used identically (same transport, same protocol) by manual/scriptable access and by Auris Nexus — never two mechanisms.

## 14. Open Items

Carried forward because the brainstorming session was deliberately frozen before reaching them. Items since decided were removed from this list and their decision written into the owning section: endpoint exclusivity (§3.1), output-mode selection and parser (§5), settings catalog and per-setting elevation (§3.8.1), log rotation/retention (§11), single-instance enforcement (§7 step 0), service account (§10.7). Decided-but-unimplemented work is tracked in §15.6.

- Exact `state.json` schema fields and the schema-version migration mechanism (§3.7).
- `StateSync` audio-availability flag: exact field/encoding, to be defined jointly with `tools/protocol-gen/` schema work (root §5.4, §6.5 here).
- `GestureStart`/`GestureEnd` exact naming/encoding and the sliding-timeout duration for the echo-suppression mechanism (§3.6), to be finalized jointly with `tools/protocol-gen/` schema work and Auris Pod's own doc once it exists.
- The firmware-side "a `StateSync` must never itself trigger an outgoing Pod event" contract (§3.6) needs to actually be written down in Auris Pod's own doc once it exists — noted here so it isn't lost in the meantime.
- Backpressure/overflow policy for an individual AurisPair's mailbox (deferred — considered AurisPair-internal, not architectural) (§4).
- Whether a dedicated connection-fault supervisor is needed beyond structured `try`/`finally` cleanup (§10.4).
- **Handshake initiation and every other Pod↔Service protocol shape** (who starts the handshake, how a Pod already connected before Service start is re-handshaken, message set beyond root §5.3): to be designed jointly — questions and proposals with pros and cons — when the protocol work starts, together with `tools/protocol-gen/` and Auris Pod's own doc. The scaffold's `HandshakeRequest` is a compile-only placeholder, **not an agreed design** (§15.3).
- Whether WinUSB device access and Core Audio endpoint volume/mute actually work under the virtual service account (§10.7) — to verify during the respective backend work; if not, the account choice is revisited explicitly.
- Audio groups — one Pod driving several mirrored cards (§3.13): future feature, not planned; its policy questions are listed there.
- Service self-update/deployment story (distinct from the Pod firmware update flow, which the root document already defers — root §9).
- Exact impersonation/elevation API calls (high-level approach fixed in §10.2; line-level implementation detail belongs here later or in code).
- Whether Virtual Pod grows a GUI (slider/mute mirroring the Pod's on-device controls) for real-time interactive testing, beyond its initial console form (§9).
- Whether it's worth also watching `settings.json` for out-of-band manual edits (`FileSystemWatcher`), on top of the already-decided in-process notification for command-driven changes (§3.8).

Some of the items above have a **provisional** implementation in the scaffold — see §15.3. Provisional means "chosen so the code compiles and the flows can be tested, isolated so it is cheap to change"; it does not close the item.

## 15. Implementation Scaffold

The architecture in §2–§11 is implemented as a compiling, tested skeleton. Real hardware backends (WinUSB, Core Audio) and the debug bridge are not implemented yet; everything else in the main flows is real code, exercised against in-process simulated backends.

### 15.1 Layout

| Path | Contents |
|---|---|
| `Auris.slnx`, `Directory.Build.props`, `Directory.Packages.props` (repo root) | Solution; shared build settings (nullable warnings as errors); central package versions |
| `src/Auris.Contracts/Protocol/` | Control-channel types — **hand-written placeholder** for `tools/protocol-gen/` output (root §5.4), plus the generic `ControlFrame` codec |
| `src/Auris.Contracts/Pipe/` | Pipe envelopes (`request`/`response`/`event`), status enums, DTOs, event names, shared JSON options |
| `src/Auris.Service/Orchestration/` | Orchestrator (§3.1), its mailbox and messages, Device Registry, Pairing Manager, Association Arbiter, Command Router, Event Publisher |
| `src/Auris.Service/Pods/` | `IPodTransport`, `IPodDiscoverySource`, `PodLink` (§3.4), compatibility policy (root §5.6) |
| `src/Auris.Service/Audio/` | Endpoint abstractions, `AudioLink` (§3.5) |
| `src/Auris.Service/Pairing/` | `AurisPair` with echo suppression (§3.6) |
| `src/Auris.Service/Discovery/` | Pod/Audio Watchers as `BackgroundService`s (§3.2, §3.3); placeholder real backends |
| `src/Auris.Service/Pipe/` | Pipe Listener, UI Pipe Session, UI Pipe Registry, DACL/session/elevation checks (§3.9–§3.11, §10.1–§10.2) |
| `src/Auris.Service/Persistence/`, `Settings/` | `state.json` and `settings.json` owners (§3.7, §3.8) |
| `src/Auris.Service/Simulation/` | In-memory simulated Pods (speaking real encoded frames) and audio endpoints |
| `src/Auris.Service/Hosting/` | Options, paths, DI composition root (`AddAurisService`), Serilog level binding |
| `tests/Auris.Service.Tests/` | Unit tests (parser, frame codec) and flow tests running the full composition in-process |

### 15.2 Runtime Wiring Notes

- **Mailbox split from the Orchestrator.** `OrchestratorMailbox` owns the channel and implements `IOrchestratorInbox` (producers) and `ICommandDispatcher` (pipe sessions). This breaks the DI cycle Orchestrator → Registry → PodLink → Orchestrator.
- **Bootstrap (§7).** Watchers start their sources (live registration first, then enumeration) and post discoveries into the mailbox as they arrive. `BootstrapCoordinator` completes when both watchers have enumerated and persistence has loaded; the Orchestrator then applies persisted state, rebuilds pairs and pushes availability in one message. Commands arriving earlier get `initializing` (only `status`/`help` are served).
- **Hosted-service order** is significant: Settings → Pipe Listener → Pod Watcher → Audio Watcher → Orchestrator. The host stops them in reverse, so the Orchestrator drains, tears down, flushes and broadcasts `service-stopping` before the Pipe Listener closes sessions (§8).
- **PodLink survives reconnects**: one per registry entry, with a transport attached per physical session; stale session reports are discarded by session ID. An `AurisPair` exists for as long as its association does and is *suspended* (via availability updates) rather than destroyed when a side disappears.
- **Echo suppression (§3.6)** uses a single `TimeProvider` timer re-armed on every gesture packet; a timeout message is honored only if the elapsed time since the last packet really exceeds the timeout, so a stale timer firing is harmless. Non-forced StateSyncs identical to the last one sent are skipped (absorbs a late echo right after the resync); forced syncs (activation, resync, reconnect) always go out.
- **Backends are chosen once in DI** (§9) by `Auris:Simulation:Enabled`. `appsettings.Development.json` enables simulation (3 Pods incl. one incompatible, 3 endpoints), a dev data directory under `%LOCALAPPDATA%\Auris\dev` and pipe `Auris.Service.Dev`. With simulation off, placeholder `UsbPodDiscovery`/`CoreAudioBackend` log a warning and detect nothing.
- **Pipe buffers** are 64 KB so an event burst does not require the client to be mid-read; a session's final flush is bounded (2 s) so a non-reading client cannot pin shutdown or its own session.

### 15.3 Provisional Choices (each maps to an open item in §14)

Only choices still tied to an open §14 item are listed here; choices since decided moved to their owning sections, and the code changes they require are in §15.6.

| Open item | Provisional choice | Where to change it |
|---|---|---|
| `state.json` schema | `SchemaVersion` 1: pods (serial, name, paired endpoint), audios (id, friendly name, flow, name); unknown version fails startup; unreadable file is quarantined | `PersistedState`, `JsonFilePersistenceManager` |
| StateSync availability flag | `StateSyncFlags.Paired` / `AudioAvailable`; volume as basis points | `Contracts/Protocol/ControlMessages.cs` (placeholder) |
| Handshake initiation | Compile-only placeholder: Service sends `HandshakeRequest`, Pod answers `Handshake`. **Not an agreed design** — to be discussed when the protocol is built | protocol placeholder, `PodLink` |

### 15.4 Command Catalog

Per §5, this grows with each implemented command. Text mode: first line `OK[: message]` or `ERROR <status>: message`, record blocks of `key: value`, terminated by an empty line. JSON mode: one `response` envelope per request, `event` envelopes pushed at any time.

| Command | Target | Notes |
|---|---|---|
| `help` | Router | Available while initializing |
| `status` | Router | Phase, versions, counts. Available while initializing |
| `mode --output <text\|json>` | Session | Session-local, never reaches the Orchestrator. Per-command `--output` override: not implemented yet (§15.6) |
| `exit` | Session | Closes the connection |
| `list-pods` / `list-audio` | Device Registry | |
| `pair --serial S --endpoint E` | Pairing Manager + Arbiter | Replaces a previous association of the Pod; persists |
| `unpair --serial S` | Pairing Manager | Pod returns to orphan; persists |
| `pair-status --serial S` | AurisPair | Operational, gesture-active, live volume/mute |
| `set-name (--serial S \| --endpoint E) --name N` | Device Registry | Empty name clears; persists (§6.1 trigger) |
| `forget --serial S` | Pairing Manager + Registry | Drops every saved attribute; absent Pod disappears |
| `set-volume --serial S --level 0-100` | AurisPair | Requires an operational pair |
| `set-mute --serial S --state on\|off\|toggle` | AurisPair | Requires an operational pair |
| `get-setting [--key K]` / `set-setting --key K --value V` | Settings Manager | Forwarded; `set-setting` broadcasts `setting-changed` |
| `force-resync --serial S` | AurisPair | **Privileged** — sends an authoritative StateSync |

Events: `service-status-changed`, `service-stopping`, `pod-changed`, `pod-removed`, `audio-changed`, `audio-removed`, `setting-changed`.

Manual use from PowerShell (dev pipe name shown):

```powershell
$p = [System.IO.Pipes.NamedPipeClientStream]::new('.', 'Auris.Service.Dev', 'InOut'); $p.Connect(3000)
$w = [System.IO.StreamWriter]::new($p); $w.AutoFlush = $true; $r = [System.IO.StreamReader]::new($p)
$w.WriteLine('list-pods'); while (($l = $r.ReadLine()) -ne '') { $l }
```

### 15.5 Build, Run, Test

- `dotnet build Auris.slnx` — must stay at 0 warnings.
- `dotnet test Auris.slnx` — flow tests run the real composition in-process (unique pipe name, temp data directory, simulated backends) and await state through events and simulated devices rather than sleeping.
- `dotnet run --project src/Auris.Service` — Development environment, simulation on, console + file logging.

### 15.6 Backlog: Decided, Not Yet Implemented

Where the scaffold still differs from a decision recorded in this document. Remove an entry in the same change that implements it.

| Decision | Scaffold today | Change needed |
|---|---|---|
| Endpoint exclusivity is a fixed rule (§3.1) | Configurable via `Auris:Pairing:ExclusiveEndpoints` | Remove the option; Arbiter always enforces |
| Output mode: connection mode + per-command `--output` override, reserved global option; JSON envelope always answered in JSON (§5) | Only `mode --output`; envelope on a text connection gets a text reply | Session strips `--output`, applies override to that response only; envelope replies in JSON |
| Parser with declared option schema per command (§5) | Tokenizer only; unknown options silently ignored | Option schema in each command definition; reject unknown options; typed validation; `help <verb>` |
| Settings catalog (§3.8.1) | Only `log-verbosity`; gesture timeout in `appsettings.json`; log retention hard-coded | Add remaining settings with full metadata, `reset-setting`, logger rebuild for retention/size, move gesture timeout and console-session check to runtime settings |
| Single-instance lock file (§7 step 0) | Only the pipe `FirstPipeInstance` check, via `StopApplication()` (exit code 0, other services still start) | Lock file acquired in `Program.cs` before building the host; non-zero exit; precise pipe error message |
| Service name `AurisService`, display name "Auris Service" (§12) | `ServiceName = "Auris Service"` | Fix in `Program.cs` |
| Virtual service account (§10.7) | No install story yet | Install script/doc: registration, account, `%ProgramData%\Auris` ACL, Event Log source |

Also still to do (from earlier sections, not new decisions): Windows Event Log sink (§11), `STOP_PENDING` checkpoints (§8 step 2 — currently bounded by `HostOptions.ShutdownTimeout` = 15 s), debug bridge + Virtual Pod (§9), real WinUSB and Core Audio backends (§3.2, §3.3, §3.5).
