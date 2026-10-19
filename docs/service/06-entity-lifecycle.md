# 6. Entity Lifecycle and State Model

## 6.1 Persistence Trigger Rule

A Pod or Audio entity starts as **live/ephemeral** — it simply reflects what is currently physically present (from Watcher discovery or bootstrap enumeration) and disappears from the registry the moment it's no longer present. The moment it acquires **any attribute saved to configuration** (an association, a custom name, etc.) it becomes **persisted**: it survives disconnection/absence (shown with the appropriate disconnected/absent state) and is removed from the registry only by explicit user deletion. An entity never touched by configuration simply vanishes when no longer present — there is nothing to remember.

**A Pod is persisted from its first handshake**, configured or not (decided and built 2026-10-08 — [root §5.8](../root/05-interoperability.md)): "saved here" then means it has connected to this PC at least once, which is what Auris Pod Creator and the loader rules need to tell a Pod that went silent from one never seen. Audio entities keep the rule above. **Forget** clears every saved attribute and the registration and writes `state.json` at once, so the file no longer holds the Pod even while it is connected. A connected Pod stays in memory, listed and reset, until it leaves, then is pruned like any ephemeral entity; if it is still connected at the next start, or plugged in again, its handshake saves it again. Nothing is left pending for shutdown, so a crash cannot undo a Forget. Rejected (2026-10-08): ejecting the Pod on Forget (it comes back at the next plug or boot anyway, and Windows can veto the eject), and a blocklist of forgotten serials (nothing needs it).

## 6.2 Pod States

Canonical short names (used in code, `list-pods`, and Nexus), each PodLink's own connectivity/handshake fact plus — where noted — a read of AudioLink's current presence relayed live through the AurisPair reference (§6.6), not a fact PodLink stores independently:

| State | Meaning |
|---|---|
| `Handshaking` | Connected, discovered (serial known via USB descriptor or the debug-pipe preamble, [§9](09-debug-bridge.md)/[§16.2](16-pod-protocol.md)), `HandshakeRequest` sent, no `Handshake` reply yet |
| `Orphaned` | Connected, compatible, no AurisPair |
| `Incompatible` | Connected, `Handshake` completed, `ProtocolVersion` mismatch ([root §5.6](../root/05-interoperability.md)) |
| `Paired` | Connected, compatible, AurisPair exists and its AudioLink currently reports present |
| `PairedAudioUnavailable` | Connected, compatible, AurisPair exists but its AudioLink currently reports absent — volume/mute controls must not be shown on the Pod's own screen or presented as live-controllable in Nexus, since there is no live counterpart with known current values |
| `Warning` | Connected, malformed/inconsistent data received ([§10.4](10-security.md)) |
| `Disconnected` | Not currently connected, persisted (§6.1) |
| `Removed` | Explicitly deleted by the user |
| `WaitingForLoader` | A firmware update is waiting for the user to put the Pod into its loader by hand ([§23.4](23-pod-firmware-update.md)). Absent from USB is expected here |
| `Updating` | A firmware update is entering the loader, writing, or restarting the Pod ([§23.6](23-pod-firmware-update.md)). Not a disconnect |
| `InLoader` | A known Pod's boot ROM loader is present with no update running and its flash holds an Auris image ([§23.4](23-pod-firmware-update.md)); without one the Pod stays `Disconnected` |

The three firmware states (added 2026-10-03) take precedence over everything else in the table: during an update the Pod leaves USB as part of the plan. A Pod in one of them is also kept in the registry while absent, even with nothing saved (§6.1), so an unnamed, unpaired Pod is not announced as removed half way through its update.

`Paired`/`PairedAudioUnavailable` only exist while an AurisPair does — PodLink itself only ever tracks `Handshaking`/`Incompatible`/`Warning`/`Disconnected`/`Removed`/"has a pair or not"; the audio-availability half of those two composite states is always read from the pair, never duplicated onto PodLink.

## 6.3 Audio States

Same relay pattern, mirrored: AudioLink's own presence fact, plus — where noted — PodLink's current liveness read through the AurisPair reference.

| State | Meaning |
|---|---|
| `Idle` | Present, and either no AurisPair or a paired Pod that is not live — system-wide discovery only, no live subscription |
| `Active` | Present, AurisPair exists and its PodLink currently reports connected/live (live subscription active, §6.4) |
| `Disconnected` | Absent, AurisPair persisted (§6.1) — the pairing exists, the card is disconnected |
| *(not tracked)* | Absent, unpaired — nothing persisted, nothing to show |

## 6.4 Activation Asymmetry

PodLink's live session activates from its own connectivity + compatibility check alone, independent of pairing. AudioLink's live Windows event subscription activates only once the full chain is operational: an AurisPair exists **and** its PodLink is connected/live. This is intentional, not an oversight — there is no consumer for a card's live events if its Pod isn't there.

## 6.5 Protocol Implication (decided)

Because of the "paired but audio disconnected" state (§6.2), the `StateSync` message ([root §5.3](../root/05-interoperability.md) v1 message set) carries an explicit audio-availability flag, not just volume/mute values — the Pod cannot otherwise distinguish "no update because nothing changed" from "no live counterpart exists at all." Confirmed sufficient: the existing 2-bit `Paired`/`AudioAvailable` flag pair already expresses every link-status transition needed — orphaned (`Paired` clear), newly paired (`Paired` sets), audio lost while paired (`AudioAvailable` clears), audio restored while paired (`AudioAvailable` sets). `Paired` clear with `AudioAvailable` set is the one unused combination and must be treated as orphaned regardless, defensively. See [§16.1](16-pod-protocol.md) for the exact field layout. The AurisPair computes and sends this composite state once formed; for an orphan Pod (no AurisPair yet), the Orchestrator (via its direct/autonomous access to PodLink, [§3.1](03-macro-architecture.md)) sends the initial "you are orphaned" state right after handshake.

## 6.6 AurisPair Channel State

AurisPair does **not** get its own state by multiplying Pod states × Audio states — that combinatorial information already lives entirely on PodLink and AudioLink (§6.2, §6.3), each reading the other's current fact through the pair. What AurisPair itself concretely owns is the state of **the channel between them**:

- **`Operational`** — both PodLink and AudioLink are currently live; the direct hot-path channel ([§3.6](03-macro-architecture.md)) is wired and actively relaying actuation and availability facts in both directions. This is the word `pair-status` ([§15.4](15-implementation.md)) already reports.
- **`Suspended`** — either side is currently unavailable; the hot-path channel is torn down and nothing is relayed, but the association persists (§6.1, [§15.2](15-implementation.md)) rather than the AurisPair being destroyed. An endpoint that fails while still present (e.g. access denied under the service account, [§10.7](10-security.md)) stays suspended until its next availability change: there is no timed retry, which would be polling ([root §4.1](../../CLAUDE.md)).

Orthogonal to `ChannelState`, AurisPair also owns **`IsChangeInProgress`** — the echo-suppression gating flag from [§3.6](03-macro-architecture.md), set between a `ChangeStart` and its matching `ChangeEnd`/timeout. It's a transient flag layered on `ChannelState`, not a separate state value, and it's only ever meaningful while `Operational`.

`pair-status` ([§15.4](15-implementation.md)) reports `ChannelState`, `IsChangeInProgress`, and both links' current volume/mute as one composite read — a display projection of what PodLink/AudioLink/AurisPair each already know, not evidence that AurisPair independently tracks Pod- or Audio-shaped state of its own.
