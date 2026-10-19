# 16. Pod Control-Channel Protocol (v1)

Every decision about the Service↔Pod wire protocol ([root §5.3/§5.4/§5.6](../root/05-interoperability.md)) that has no natural home elsewhere in this document. Bilateral with [pod §2](../pod/02-usb-transport.md) (firmware side). The **schema** `tools/protocol-gen/schema/control_protocol.yaml` is the source of truth for the wire format; `ControlMessages.g.cs` and the Pod's `generated/auris_protocol.h` are generated from it ([root §5.4](../root/05-interoperability.md)). Current `protocol_version`: **7**.
## 16.1 Message Catalog and Frame Format

**One USB transfer carries one or more whole frames; a frame never spans two transfers** (2026-09-18, mirrored in [pod §2.3](../pod/02-usb-transport.md)). USB preserves transfer boundaries and the largest frame is 26 bytes against a 64-byte max packet, so neither side buffers across transfers. Service sends one frame per write; the Pod tolerates coalescing anyway.

`FrameSize = 64` bytes, but frames are **never zero-padded** — a transfer is exactly `HeaderSize (1) + sizeof(payload)`. Short Interrupt packets cost nothing and are the throughput lever during a rapid drag; the declared max packet only bounds buffer footprint and bandwidth reservation, both negligible here.

**Message IDs are split by direction** — Service→Pod `0x01–0x7F`, Pod→Service `0x81–0xFF` — and allocation is **append-only**: a retired ID or name is never reused. Enforced since 2026-09-30: the schema has a `retired:` list, and `generate.py` refuses a message reusing a retired ID or name, and an ID the committed C# output still lists that vanished from the schema without being retired (`tools/protocol-gen/README.md`).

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
| `0x09` | `EnterLoader` *(pinned, [§23.1](23-pod-firmware-update.md), protocol 3)* | S→P | — | 1 |
| `0x81` | `Handshake` *(pinned, §16.2)* | P→S | ProtocolVersion:u16, FirmwareVersion:3 bytes (Major.Minor.Patch, u8 each), BuildType:u8 (protocol 4) | 7 |
| `0x82` | `VolumeChanged` | P→S | Volume:u16 | 3 |
| `0x83` | `MuteToggled` | P→S | Muted:u8 | 2 |
| `0x84` | `ChangeStart` ([§3.6](03-macro-architecture.md), §16.3) | P→S | — | 1 |
| `0x85` | `ChangeEnd` ([§3.6](03-macro-architecture.md), §16.3) | P→S | — | 1 |
| `0x86` | `ResyncRequest` (§16.6) | P→S | — | 1 |
| `0x87` | `EnterLoaderAck` *(pinned, [§23.1](23-pod-firmware-update.md), protocol 3)* | P→S | — | 1 |
| `0x88` | `ReconnectRequest` (§16.5, protocol 6) | P→S | — | 1 |

Volume is in basis points (0–10000). No `Heartbeat` exists — §16.5.

**`SetVolume`/`SetMute` are debug injection, not state.** They tell the Pod to behave *as though the user had just done this on its display*: the Pod replays each through its own interaction path and answers with a full `ChangeStart` → `VolumeChanged`/`MuteToggled` → `ChangeEnd` bracket, the value provisional until a `StateSync` confirms it ([root §5.1](../root/05-interoperability.md)). They exist to drive and reproduce Pod-originated behaviour deterministically. They are **never** a narrower `StateSync`: an endpoint change always reaches the Pod as a whole `StateSync`. Because they make the Pod act as the user they are **developer tools on both sides**: Dev-Release-only in Service (`inject-volume`/`inject-mute`, [§15.4](15-implementation.md), [§18.1](18-release-variants.md)), and handled only by a Pod built with developer tools — Release firmware drops them, so Service refuses injection for a Pod whose `BuildType` is Release ([root §5.7](../root/05-interoperability.md)). They write to the `PodLink`, not the pair, so everything that follows is ordinary Pod input — and they work on an unpaired Pod too.

## 16.2 Handshake, Compatibility, and Stability

**Service always initiates.** It sends `HandshakeRequest` the instant it obtains a fresh transport for a Pod — live arrival or bootstrap enumeration alike ([§7](07-startup.md), [§3.4](03-macro-architecture.md)) — so one code path covers both. The Pod only ever answers. One more occasion: `reconnect-pod` sends it again on an attached transport at a user's request, and so does the Pod's own `ReconnectRequest` (§16.5); the session is then treated as fresh (not live, only pinned messages sent, earlier Pod frames dropped as pre-handshake), so the Pod comes back as from a replug.

**Handshake timeout is a transport property, set by the factory.** `IPodTransport.HandshakeTimeout`: `UsbPodDiscovery` uses the deployment-config value (3 s); `DebugPipePodDiscovery` its own setting, defaulting to the same 3 s: every debug-pipe client (Virtual Pod, the test bench) is scripted and answers in milliseconds. It stays a separate setting because the two transports are deployed independently. (It was ~10 min until 2026-10-11, chosen for a `Handshake` typed by hand at the retired Virtual Pod console.) `PodLink` just reads it. A timeout puts the Pod in `Warning`, and a compatible `Handshake` arriving late still completes the session, so a slow Pod recovers without a replug. Rejected: one global timeout (cannot serve both), a separate policy keyed by transport type (pure indirection).

**The serial lives outside `Handshake`.** It is a hardware-identity fact: from the USB descriptor at discovery ([§3.2](03-macro-architecture.md)), or the debug pipe's pre-handshake preamble ([§9](09-debug-bridge.md)) — known before `HandshakeRequest` is sent. Carrying it again would create two sources of truth for Device Registry's key. `Handshake` carries only what needs live code to answer: `ProtocolVersion`, `FirmwareVersion` and `BuildType`. (It carried `Serial` until 2026-09-13.)

**Compatibility ([root §5.6](../root/05-interoperability.md))**: exact `protocol_version` match. On mismatch Service replies `HandshakeRejected` with `ExpectedProtocolVersion`; the Pod compares it with its own to show *which side* is out of date (`Expected > Mine` → update the Pod; `Expected < Mine` → update the PC software), with no reason code needed. The check is one isolated policy step (`PodLink`'s compatibility policy). Protocol 7 (2026-10-17) changes no shape: it is the 1.0 cut-off, so every 0.x Pod shows as incompatible and is offered the update, and a 1.0 Pod on a 0.x PC asks for the PC update.

**Permanent stability rule** for `HandshakeRequest`, `Handshake`, `HandshakeRejected` (and `EnterLoader`/`EnterLoaderAck`, [§23.1](23-pod-firmware-update.md)) only:
- Their IDs are reserved forever — never renumbered or recycled.
- Their fields are append-only and fixed-offset forever — `ProtocolVersion`/`ExpectedProtocolVersion` stays the first field after the header; anything new is appended.

This is what lets any future Service read the version out of any past or future Pod's `Handshake`, and what makes a min/max version policy possible without a wire change. An incompatible Pod's `FirmwareVersion` and `BuildType` are read from the pinned bytes too, each when the frame is long enough to hold it (how a legacy Pod is recognised for firmware update, [§23.4](23-pod-firmware-update.md), and which build its update keeps).

**`FirmwareVersion`**: `Major.Minor.Patch`, three u8, appended after `ProtocolVersion`. Informational for compatibility; used by firmware update ([§23](23-pod-firmware-update.md)).

**`BuildType`** (protocol 4, 2026-10-09): `Release` 0, `DevRelease` 1, `Debug` 2 — whether the firmware carries developer tools ([pod §7.2](../pod/07-toolchain-build.md)). Appended after `FirmwareVersion`; a `Handshake` without it (protocol 3 and older) and a value Service does not know both read as `Release` (`PodBuildTypes.FromWire`), the side without developer features. Service keeps the last one seen per Pod (from a Handshake, or from the image in its loader), reports it as `build-type` in `list-pods` ([§15.4](15-implementation.md)), and gates Pod-bound developer commands on it; what it means for updates is [root §5.7](../root/05-interoperability.md).

**Drop everything before the session's `Handshake`.** When a Service process dies without sending `ServiceStopping`, the device stays enumerated and one Pod→Service frame can already be in the endpoint hardware. The Pod cannot recall it: it keeps the in-flight transfer by design, and TinyUSB's device stack has no abort API (closing the IN endpoint would reset the data toggle, making the host silently drop the *next* packet — far worse). So the next Service's first read completes with that orphan frame. Reproduced on hardware 2026-09-19 (host killed mid-bracket, device left enumerated): the orphan `VolumeChanged` arrived **12 ms after the handle opened, before `HandshakeRequest` was even sent**. (A cable pull raises a bus reset and clears it; only a *process* death leaves it.)

**Rule, implemented in `PodLink`'s read loop (2026-09-21)**: until the session's `Handshake` has been **received** (not requested — the frame can precede the request), drop every inbound frame on that transport, ahead of the ID read and the dispatcher, **reporting nothing** — so a dead session's leftovers cannot put a fresh session in `Warning`. The gate lifts as soon as a `Handshake`'s pinned version prefix is readable, compatible or not. The orphan can be a `ResyncRequest`; dropping it costs nothing, because the `Handshake` that follows makes the Pod live and `ApplyAvailability` sends a forced `StateSync` anyway.

## 16.3 Change Brackets

`ChangeStart`/`ChangeEnd` bracket *any* Pod-originated change — a continuous drag and a discrete mute tap alike — for the echo suppression of [§3.6](03-macro-architecture.md). Both are empty. The sliding timeout is `change-timeout-ms` ([§3.8.1](03-macro-architecture.md), default 1500 ms). They deliberately carry no *kind* of change: Service learns it from the bracket's first value, the Pod knows it from the touch ([§3.6](03-macro-architecture.md)).

## 16.4 Audio Identity (`AudioName`)

Lets the Pod show which endpoint it drives and the right glyph (mic vs. speaker; the Pod's main screen now shows its own name, §16.7, and keeps the alias for its settings panel). Content comes from the stored fields of that endpoint ([§3.7](03-macro-architecture.md)): its Auris `name` when set, otherwise the endpoint half of its Windows name (`PKEY_Device_DeviceDesc`, "Headset G635" — not the composed name, which 24 characters would truncate; user, 2026-09-14), and its `flow`.

Sent (forced, never deduplicated) when `Paired` sets, when the paired entity changes while paired (re-pair), when `AudioAvailable` sets, and when **the paired endpoint's saved name changes while paired** (`set-name --endpoint`; user, 2026-09-13). Alias capped at 24 bytes, UTF-8, cut on a character boundary (the Pod's fonts cover Latin-1, [pod §4.6.1](../pod/04-display-rendering.md)); `Flow` carries Core Audio's `EDataFlow` value, Render 0, Capture 1.

## 16.5 Service-Down Detection (no polling)

No periodic Service→Pod traffic exists anywhere ([root §4.1](../../CLAUDE.md)). Two event-driven mechanisms:

- **USB bus events (primary)**, built and hardware-confirmed 2026-10-02 ([pod §2.7](../pod/02-usb-transport.md)). A disabled device and a PC sleep both suspend the bus and the Pod goes dark at once ([pod §2.10](../pod/02-usb-transport.md)). Re-enabling mounts the device and Service starts a new session. Waking from S3 only resumes the bus: Service was frozen with its handle open and carries on with the same session, so the Pod restores its controls by itself and nothing is asked of Service. Nothing Service-side was needed.
- **Lazy failure detection (fallback, a killed Service with the bus still active)**. USB gives no signal for "the one application talking to the device died" — SOF and suspend are driven by the host controller, not the application. The Pod detects it lazily on traffic it sends anyway: a frame not completed within a bounded window (1000 ms) means nobody is reading. Costs nothing while untouched; the trade, accepted, is that an idle Pod's display is only guaranteed fresh at the next interaction.

  **The window is a time, but the backlog it permits is a frame count.** The Pod keeps emitting into a gone host until the ~1 s window closes, everything queuing behind the stuck frame. At gesture rate its 16-slot TX queue never overflowed; under load pacing (~164 frames/s, measured 2026-09-19) the same kill dropped 135 frames. The bound is 16 slots against *1 s × frame rate*. Harmless — those frames target a host that no longer exists, and the next session opens with `Handshake` and a full `StateSync` — but never restate the guarantee without the rate.
- **Recovery from a wrong verdict: the Pod asks** (protocol 6, 2026-10-15). A Service that is alive but stops reading for longer than the window (stuck, overloaded, paused in a debugger) is declared gone just like a dead one, and this side cannot tell the silent Pod from an idle one without polling. The Pod can: the frame its verdict gave up on stays in flight, and if it completes after all a host is reading again, so the Pod sends one `ReconnectRequest`. A tap on its no-service screen sends one too, but only with nothing in flight, so an unread request blocks the next tap and no timer limits the rate ([pod §2.7](../pod/02-usb-transport.md)). Service answers a live session exactly as `reconnect-pod` does ([§15.4](15-implementation.md)); during a handshake the request is a pre-handshake frame and is dropped (§16.2), and a new Service that receives it opens its own session anyway. A Pod-initiated handshake was rejected: Service always initiates (§16.2), and the request keeps that. Alternatives rejected with the user: a Service-side probe (it would need a timer, [root §4.1](../../CLAUDE.md)), and the Pod resuming on the late completion without a handshake (it cannot tell the same Service from a new one, the session mix-up [pod §2.7](../pod/02-usb-transport.md) fixed).
- **Graceful shutdown stays explicit**: `ServiceStopping` is pushed on every ordinary stop, so the common case never depends on the fallback.

## 16.6 `ResyncRequest`, and Why Echo Suppression Is Not Load-Bearing

Added 2026-09-19 with a Pod-side echo filter, from one observation: **[§3.6](03-macro-architecture.md)'s suppression cannot be airtight from Service's side.** Service decides to suppress on *receiving* `ChangeStart`, but a `StateSync` dispatched a moment earlier is already on the wire. The window is structural, not a defect.

- **The Pod filters echoes itself** while a bracket is open: it drops the field its gesture edits, keeps the other one and always applies `Flags` ([pod §2.7](../pod/02-usb-transport.md); before 2026-10-14 it dropped both values). Service-side suppression therefore remains worthwhile as **traffic control** and for a visually clean drag, but is **no longer what makes the system correct** — a Service that echoes by mistake is a performance bug, not a correctness one. Not a licence to relax [§3.6](03-macro-architecture.md).
- **`ResyncRequest`** lets the Pod ask for the state it never received: standalone (never inside a bracket), no payload, meaning "give me the status". The Pod arms it on `ChangeEnd`, disarms on any inbound `StateSync` or a new `ChangeStart`, and asks once per arming.

**Service answers unconditionally** (`AurisPair`, `PodInputKind.ResyncRequest` → forced `StateSync`, since 2026-09-21 — before that the firmware sent it and `PodLink` treated it as "unexpected", putting the Pod in `Warning`). "Unconditionally" means three branches that would otherwise withhold it:
- **Forced**, so [§15.2](15-implementation.md)'s dedup cannot swallow it — the Pod asks precisely when its value may equal the last one sent.
- **Ahead of the operational gate**, so a suspended pair answers with its honest flags-only sync; an endpoint fault suspends and sends its own forced sync, so the Pod is answered either way.
- **Not subject to suppression**: a request racing a new gesture is answered mid-bracket and the Pod filters what it must.

An **orphan** Pod has no `AurisPair` to answer; the frame is legal (not a `Warning`), and the case is near-unreachable since `unpair` pushes a `Flags: None` sync that disarms the request.

**An unanswered request is the Pod's own signal.** §16.5 keys on a frame *not completing*; a Service whose read loop is alive but whose answer never comes completes every frame and stalls nothing (confirmed on a bench that read and stayed silent: the Pod stayed live and permanently stale). The Pod therefore treats the unanswered request as a state of its own, `Unanswered` ([pod §2.8](../pod/02-usb-transport.md)). (A 2026-09-19 claim here that §16.5 would catch it was disproven the same day.)

Recovery is symmetric: `change-timeout-ms` recovers *Service* from a lost `ChangeEnd`; `ResyncRequest` recovers *the Pod* from a lost resync.

**Timing.** The Pod keys its wait on *delivery*: once its `ChangeEnd` is delivered (the transfer completed, so the host took the bytes), Service has it and owes a resync now, so the Pod waits only a short grace (`resync-grace-ms`, 400 ms) before asking. The long wait (`resync-timeout-ms`, 2000 ms) survives only where the Pod's own TX queue dropped the `ChangeEnd` — the one case where Service really is waiting on `change-timeout-ms`. There, **the Pod's wait should sit above `change-timeout-ms`**, or it interrupts a Service that is correctly still quiet. That is a **calibration guideline, not an invariant**: nothing computes, transmits or enforces it, the Pod holds no copy of `change-timeout-ms`, and the two defaults (1500/2000) were chosen by hand to agree ([§18.2](18-release-variants.md)). (Until 2026-09-21 this section described Service computing the margin and sending it to the Pod each session; that mechanism never existed and was retired.)

**Pod overrides** of these values travel as the whole tunables set over the **Bulk data channel**, never as control-channel messages (§16.8).

## 16.7 Pod Identity (`PodName`, protocol 2)

Added 2026-09-25 with the user; the reason `protocol_version` moved from 1 to 2 (an older Pod then shows as `incompatible` instead of receiving an unknown ID). Tells the Pod its own saved name (`set-name --serial`) so its main screen shows which Pod it is. Its own message, not a field of `AudioName` or `StateSync`, because the two names change independently and a Pod has a name even unpaired.

- **Payload**: `Name`, 24 bytes, the same encoding as `AudioName`'s alias. **Empty means "no saved name"** and the Pod shows its own default ("Auris Pod"); Service never sends a fallback of its own.
- **Sent** (always, never skipped as a duplicate): when a Pod goes live (right after an accepted `Handshake`); for every live Pod at bootstrap and at `reload-state` (a Pod live before persisted state loaded could not yet be told); on `set-name --serial` for a live Pod; on `forget` (sent empty).
- **Ordering**: `PodName` → `AudioName` (if paired) → `StateSync`. `PairingManager.SendPodName` queues it on the `PodLink` directly before `RefreshAvailability` hands the pair its update; the pair sends the rest from its own mailbox, so the name is always ahead. An orphan Pod gets `PodName` → `StateSync{None}`.
- **Pod side**: kept in RAM only, cleared on every session boundary like the audio identity.
- **Not traced** ([§20](20-trace-stream.md)), since it is sent whether or not a pair exists. Covered by `PodNameTests`.

## 16.8 The Bulk Transfer (protocol 5)

Built 2026-10-13; the contract is [root §5.3.1](../root/05-interoperability.md), the Pod side [pod §2.3](../pod/02-usb-transport.md). Service's side lives in `PodLink`'s session, because the session owns both channels of one transport:

- **When.** A Dev-Release Service (`PodLinkFactory`, `AURIS_DEV_TOOLS`) runs a transfer right after every compatible `Handshake` whose transport has a Data channel, before the Pod is introduced, with the payload the Orchestrator handed the link (`PodLink.SetTunables`: the saved overrides, empty for none). `set-pod-tunable` / `reset-pod-tunable` run one at once on a connected Pod (`PodLink.TransferTunables`); a request during a transfer is queued and runs with the newest set. A normal release never sends one. Pods connected before bootstrap applies `state.json` are handed their overrides by the bootstrap step and sent them then (found live 2026-10-13: they had received an empty set).
- **The session is not live during a transfer** (`PodSessionState.Configuring`, shown to clients as `handshaking`): `TrySend` refuses and the Pod's input is dropped. When the transfer ends — echo, refusal or timeout alike — the session reports `Compatible` again, and the ordinary going-live path re-introduces the Pod (`PodName` → `AudioName` → `StateSync`). That is how every exit ends in a `StateSync`, and why an open bracket is treated as closed: the pair saw the Pod go not-live. Accepted cost: a manual transfer flips the Pod to `handshaking` (and its paired audio to idle) for the few milliseconds it takes, in Dev-Release only.
- **Waits.** `pod-bulk-write-timeout-ms` per packet written and `pod-bulk-reply-timeout-ms` per reply packet ([§3.8.1](03-macro-architecture.md)). A packet that is not a header for this set's `seq` is skipped as a leftover of an earlier, abandoned reply. The outcome is posted to the Orchestrator (`PodTunablesTransferred`) ahead of the going-live report.
- **What is recorded** (`PodEntry`): the Pod's adopted table from its echo, `delivered` (answered `Ok`, nothing saved since) and the reason a transfer did not deliver; cleared when the session ends, since the Pod holds overrides in RAM only. Reported by `get-pod-tunable` ([§19](19-per-pod-overrides.md)) and announced with `pod-changed`.
- **Transports.** WinUSB selects the Bulk pair by type, as it does the Interrupt pair; every `IPodTransport` must state `HasDataChannel` (no default implementation, after a wrapper hid the channel by not forwarding it). The debug bridge carries it on a second pipe ([§9.2](09-debug-bridge.md)); the simulated Pods have none, so they get no transfer.
- **Tests:** `BulkTransferFlowTests` (debug bridge, the test playing the Pod), hardware-checked against a real Pod 2026-10-13: a saved override sent at startup and adopted, a live save sent and adopted at once.