# Auris Service — Index

The brain of the ecosystem: a .NET 10 Windows Service (Generic Host + `UseWindowsService()`, each subsystem a `BackgroundService`) that owns all real state — Pods over WinUSB, audio endpoints over Core Audio, associations in `%ProgramData%\Auris\state.json` — and exposes everything through one named pipe. Core Audio and WinUSB interop via CsWin32; no third-party USB library. Chapters live in `docs/service/`, one per section number (numbers are stable citation IDs; §1, §2 and §13 were folded into this index and §5; §22.3 is retired).

Bound by the root rules and contracts in [`/CLAUDE.md`](../../CLAUDE.md), especially no polling, single source of truth and the single command surface.

## Rules that always apply here

- **The Orchestrator is the single hub**: blocks talk only to it (an AurisPair only to its own two links), never peer to peer ([§3](../../docs/service/03-macro-architecture.md), table §3.12).
- **Single owner per invariant**: mutable state belongs to one `Channel<T>` mailbox; never parallelise inside one owner's stream; never block on I/O inside a mailbox (use true overlapped I/O); data crossing a mailbox is immutable or a one-way handoff ([§4](../../docs/service/04-concurrency.md)).
- **A Pod never echoes**: `StateSync` is receive-only on the Pod; outgoing volume/mute only from genuine touch ([§3.6](../../docs/service/03-macro-architecture.md)).
- **Protocol and wire decisions are proposed to the user with pros and cons, never decided alone**; the wire format is the `tools/protocol-gen` schema, regenerated for both sides, IDs append-only ([§16](../../docs/service/16-pod-protocol.md)).
- **A command, event or setting added to the code is added to [§15.4](../../docs/service/15-implementation.md) / [§3.8.1](../../docs/service/03-macro-architecture.md) in the same change.** Developer-only ones are wrapped in `#if AURIS_DEV_TOOLS` so they are not declared at all in Release ([§18.3](../../docs/service/18-release-variants.md)).
- **Protocol and architectural magic values are Dev-Release tunables** (Developer category), never user settings and ideally not unreachable constants.
- **A breaking `state.json` change is a major bump with its own migration step** in Auris Setup's `migrate-state.ps1`; everything else stays additive (minor bump) ([§3.7](../../docs/service/03-macro-architecture.md)).
- **Stop the Service before hand-editing `settings.json`** — a later `set-setting` rewrites the whole file ([§3.8](../../docs/service/03-macro-architecture.md)).
- **Build at 0 warnings; tests await events, never sleep** ([§15.5](../../docs/service/15-implementation.md)). Stop a dev Service with Ctrl+C, not a kill, so the shutdown sequence runs.

## Chapters

| § | File | Read when | Skip when |
|---|---|---|---|
| 3 | [Macro-architecture](../../docs/service/03-macro-architecture.md) | Any structural work: Orchestrator and its sub-modules, watchers, PodLink/AudioLink/AurisPair, echo suppression, persistence and `state.json` versioning, **settings catalog and tiers**, re-pairing residue, future bundles | Pure protocol bytes or UI |
| 4 | [Concurrency](../../docs/service/04-concurrency.md) | Mailboxes, backpressure/coalescing, collections and reference rules, where parallelism is allowed | Single-threaded logic changes |
| 5 | [Command surface](../../docs/service/05-command-surface.md) | Pipe syntax, output modes, framing, parser; why events have no originator or sequence number | Looking up a specific command (→ §15.4) |
| 6 | [Entity lifecycle](../../docs/service/06-entity-lifecycle.md) | Pod/Audio state names, persistence trigger rule, `StateSync` flags, pair channel state | — |
| 7 | [Startup](../../docs/service/07-startup.md) | Single-instance guard, bootstrap order, the development identity (dev pipe/data dir) | Steady-state behaviour |
| 8 | [Shutdown](../../docs/service/08-shutdown.md) | Stop sequence, SCM checkpoints and wait hints | Startup |
| 9 | [Debug bridge](../../docs/service/09-debug-bridge.md) | `IPodTransport`/discovery seams, the debug pipe, VID/PID values; Virtual Pod, the firmware emulator, and its control pipe | Real-USB-only work |
| 10 | [Security](../../docs/service/10-security.md) | Pipe ACL and console-session check, why there is no elevation gate, `%ProgramData%` ACLs, service account | — |
| 11 | [Logging](../../docs/service/11-logging.md) | Serilog channels, Event Log source handling, log settings | — |
| 12 | [Naming notes](../../docs/service/12-naming-notes.md) | Naming a new type or block | Otherwise |
| 14 | [Open items](../../docs/service/14-open-items.md) | Starting Service work; what is unverified or undecided | — |
| 15 | [Implementation](../../docs/service/15-implementation.md) | Finding code (layout), runtime wiring details (Core Audio lineage, USB seams, compile gates), provisional choices, **the full command catalog**, build/run/test commands, backlog | Design rationale |
| 16 | [Pod protocol](../../docs/service/16-pod-protocol.md) | Anything on the Pod channels: message catalog, handshake/compatibility, orphan-frame rule, service-down detection, `ResyncRequest`, `AudioName`/`PodName`, the Bulk tunables transfer (§16.8) | PC-only features |
| 17 | [Audio endpoint identity](../../docs/service/17-audio-endpoint-identity.md) | Recognising endpoints across reconnects, renames, siblings, replacements; the match cascade | Pod work |
| 18 | [Release variants](../../docs/service/18-release-variants.md) | Debug/Dev-Release/Release, compile gates, calibration model (defaults vs. per-Pod overrides) | — |
| 19 | [Per-Pod overrides](../../docs/service/19-per-pod-overrides.md) | Pod tunable overrides: the contract's catalog, storage, delivery and what is reported back | — |
| 20 | [Trace stream](../../docs/service/20-trace-stream.md) | The dev trace: levels, event shape, subscriptions, zero-cost-when-off, backpressure | Normal-release work |
| 21 | [Pipe surface audit](../../docs/service/21-pipe-surface-audit.md) | Diagnostics/recovery commands (`health`, `describe-environment`, `list-rejected`, `re-enumerate`), source health detection | — |
| 22 | [First real-Pod run](../../docs/service/22-first-real-pod-run.md) | Expected timings on hardware, WinUSB P/Invoke traps, closed-transport error codes | Design work |
| 23 | [Pod firmware update](../../docs/service/23-pod-firmware-update.md) | Updating a Pod: loader discovery, PICOBOOT, slot planning and writer rules, manual path, image checks | Anything else |

## Related elsewhere

- The ecosystem contracts Service implements: [root §5](../../docs/root/05-interoperability.md).
- Firmware side of the protocol and of updates: [pod §2](../../docs/pod/02-usb-transport.md), [pod §10](../../docs/pod/10-firmware-update.md).
- The client: [nexus §4](../../docs/nexus/04-communication.md); the installer that provisions the account and ACLs: [setup §5](../../docs/setup/05-install-steps.md).
