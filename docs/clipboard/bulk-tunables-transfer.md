Bulk channel: tunables transfer — plan awaiting go-ahead (2026-10-12)
Belongs to: root §5.3/§5.4, pod §2.3/§8/§9, service §9/§14/§16/§18/§19, nexus Dev tab.

## Decisions settled in discussion (user, 2026-10-12)

- **Catalog in the contract.** Every Pod tunable (today 14: the 3 in `tunables.h`, the 11 in `ui/input_tunables.h`) is declared once in the protocol-gen schema: stable `u16` key (never reused), wire type, default, min, max. Generated into C (constants the firmware setters clamp with) and C# (`Auris.Contracts`, read by Service and Nexus). Changing the catalog bumps `protocol_version`, so a Pod and a PC never disagree on it; the Pod's echo is the safety net, not the source of ranges.
- **Integers only for now**: `u8 i8 u16 i16 u32 i32`, tag space left for `f32`, not built.
- **Key/value stream, overrides only.** A stream carries the values that differ from default; every tunable absent from the latest stream reverts to its compiled default. An empty stream = all defaults. Each entry is `key u16 · type u8 · value (1/2/4 B, LE)`; the type lets an unknown key be skipped.
- **Echo = the Pod's complete adopted table** (`key · type · value` for all tunables, defaults included) plus rejected entries (`key · type · reason`: unknown key, wrong type). Clamping is read by Service by comparing sent and echoed values. Nexus clamps what the user types to the contract ranges and shows what the Pod echoed.
- **When.** Automatic: right after the handshake, before the first `StateSync`, so the Pod shows the waiting state before the main screen. Manual: on a developer's save while connected. Dev-Release Service only sends (always one at connection, empty if nothing saved — the echo is what Nexus shows); Release Service never sends. Every firmware build receives and echoes.
- **Waiting state.** The header drops any gesture in progress (no further frame for it, arc back to the confirmed value) and shows a spinning status icon; settings disabled. Core 1 keeps running. Adoption happens on the waiting screen, crossing to Core 1 as a request. UI returns after the echo has gone out (and the `StateSync` arrives) or on timeout.
- **Service side.** Before sending the header it completes anything pending and holds back every other action toward that Pod; the pairing (`AurisPair`) ignores everything received on the control channel from the header until the transfer ends, treating an open bracket as closed. **Every way out of a transfer on Service's side ends in a `StateSync`.** A second save during a transfer is queued, latest wins.
- **Timeouts, idle-based (reset per packet, so stream-length agnostic):**
  - S1 Service: each stream packet write must complete → abort, `StateSync`.
  - P1 Pod: from header, reset on each stream packet, until `length` bytes → drop stream, `ResyncRequest`.
  - P2 Pod: each echo packet must be read by the host → drop, `ResyncRequest`.
  - S2 Service: from last stream packet, reset on each echo packet, until echo complete → values *unknown*, `StateSync`.
  - P3 Pod: from last echo packet delivered → `ResyncRequest` if no `StateSync`; this is `resync_grace_ms`'s existing meaning, reused.
  - P1/P2 are new Pod tunables (in the catalog, take effect from the next transfer); S1/S2 are Service Developer settings.
- **Abort**: bus suspend, reset or disconnect mid-transfer = timeout.
- **Integrity**: CRC failure, wrong length, oversized stream or duplicate key → whole stream rejected, Pod still echoes (status `Rejected`, its unchanged table). Unknown key / wrong type → skipped and listed, rest adopted.

## Wire format (to confirm when reviewing the schema diff)

Header, both directions, 12 bytes LE, first packet of every transfer:

| Field | Type | Meaning |
|---|---|---|
| `kind` | u8 | Payload kind. S2P `0x01–0x7F`, P2S `0x81–0xFF`, append-only like message IDs. `0x01` TunablesSet, `0x81` TunablesEcho. A reply's kind is the request's `| 0x80`. Future: theme, language, … |
| `status` | u8 | 0 in a request. Echo: `Ok`, `Rejected`, `Unsupported` (unknown kind — answered at the header, no waiting state, no payload received) |
| `seq` | u16 | Chosen by Service, repeated by the echo |
| `length` | u32 | Payload bytes after the header |
| `crc32` | u32 | Over the payload |

The payload follows in 64-byte packets (the header shares the first packet). TunablesEcho payload: `count u16`, entries, `rejected_count u16`, `key u16 · type u8 · reason u8` each. Pod's receive buffer is bounded (~512 B); a larger `length` is rejected at the header.

## Work, in order (one commit per step, each on the user's go-ahead)

1. **Schema + generator** (`tools/protocol-gen`): a `bulk:` section (header layout, kinds, statuses, value types, reject reasons) and a `tunables:` catalog (14 + P1/P2 = 16 entries, key, type, default, min, max, owner file). Generator emits C (`generated/auris_protocol.h`: header struct, kinds, `AURIS_TUNABLE_*` key/default/min/max) and C# (`ControlMessages.g.cs` or a sibling `BulkProtocol.g.cs`). `protocol_version` 4 → 5. Generator tests. Root §5.4 extended: the schema covers the Bulk header and the tunables catalog.
2. **Firmware** (`src/Auris.Pod`):
   - `tunables.c` / `ui/input_tunables.c`: ranges and defaults from the generated constants; a table mapping key → setter/getter; reset-to-default.
   - `auris_link.c`: Bulk OUT reassembly, Bulk IN multi-packet send, P1/P2 clocks (event-driven on transfer callbacks, no polling); abort on suspend/reset.
   - New `bulk_transfer.c` (Core 0): header validation, CRC, parse, apply, echo build; `control_link.c` hooks: no outgoing touch frames during a transfer, P3 after the echo, `ResyncRequest` on every failure path.
   - Core 1: a `TransferInProgress` view (spinning status icon, settings blocked, gesture dropped), the input-tunables apply request; `core1_main.c`, `main_screen.c`, `settings_panel.c`.
   - Build Dev-Release and Release; CHANGELOG `[Unreleased]`.
3. **Virtual Pod** (`tools/debug/Auris.VirtualPod.Firmware`): port of all the above, file for file; `Board/IUsbPort` gains the Bulk pair. Debug bridge: the Bulk pair as a **second message-mode pipe** per Virtual Pod (`<pipe>.VirtualPod.Data`, same serial preamble), paired by serial — closes service §14's open item as a fully parallel channel. Virtual Pod commands to inspect tunables and hold the Bulk IN read (to test P2).
4. **Service** (`src/Auris.Service`):
   - `IPodTransport` gains Bulk read/write; `WinUsbPodTransport` opens the Bulk pipes (selected by type, service §22), overlapped, a read pending only during a transfer; `DebugPipePodTransport` on the second pipe; the in-memory simulation.
   - `PodLink`: the transfer state machine (S1/S2, seq, queue-latest), after the handshake and before the first `StateSync`; then `StateSync` on every exit.
   - `AurisPair`: ignores control-channel input during a transfer.
   - `PodTunables`: from three `ushort?` to a key → `long` map built from the generated catalog; `state.json` 2.2 → 2.3, reading the old three-field shape (stale-dev-data rule applies, but the reader is cheap and keeps saved overrides).
   - `PodTunableInfo`: `Value` (saved), `Adopted` (last echo, null if unknown), `Delivered` from the echo; defaults/ranges from the contract. `set-pod-tunable` and a `reset-pod-tunables` path send immediately when connected. S1/S2 as Developer settings (§3.8.1). Events for an echo. Service §15.4 / §3.8.1 updated with the code.
   - Tests: wire-level flow tests through `Auris.VirtualPod.Client` (happy path, empty stream, timeouts on both sides, rejected stream, unknown key, gesture mid-transfer, frames in flight after the header, second save queued, suspend mid-stream).
5. **Nexus** (Dev tab only): the editor lists 16 tunables from the contract, clamps typed values to the contract range, shows saved vs. adopted (echo) per Pod, and a "transfer failed" state; strings in `UiText.resx` + string contract. CDP screenshot check.
6. **Hardware test** on a real Pod (Dev-Release firmware + dev Service): connection transfer with and without overrides, an override that changes something visible (`arc_change_rate`, `slide_settle_px_s`), a clamp, reset to defaults, kill Service mid-transfer, unplug mid-transfer, measured transfer time.
7. **Docs**: root §5.3 (Data channel built: what it carries, rules), root §5.4; pod §2.3 (exclusivity rule as built), §9 (catalog in the contract; §9.2 timing reversed: before first `StateSync`, why), §8 (tunables catalogue item closed; languages/themes remain; blob store unchanged); service §9.2 (Bulk no longer "not emulated"), §14 (debug-bridge item closed), §16 (new subsection: the Bulk transfer), §18.2, §19 (catalog from contract, delivery built, "rejects rather than clamps" replaced by "Nexus clamps typed values, shows adopted"). This file is deleted once the content is in those chapters.

## Risky points

- **Order with the handshake.** The handshake path has lost replies twice to frames queued ahead of it (pod §2.4/§2.7). The transfer starts only after Service has the `Handshake` and has validated compatibility; an incompatible Pod gets no transfer.
- **Frames in flight after the header**: covered by the pairing's ignore rule; must be tested on hardware, not only on Virtual Pod.
- **WinUSB Bulk pipe policy** (short-packet/ZLP behaviour, `RAW_IO` off) — service §22 has the Interrupt-pipe traps; Bulk may add its own.
- **`state.json` shape change** for `tunables` — additive minor bump only if old data is read; verify on the dev data.
- **Release firmware size/footprint**: small (≤ 1 KB buffer + code), to measure.
