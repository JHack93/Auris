# Pod↔Service protocol design

Resolved (2026-09-13) — see src/Auris.Service/CLAUDE.md §16 for the
consolidated Pod control-channel protocol decisions, plus §3.4 (handshake
initiation), §3.6 (change brackets), §3.7 (state.json versioning), §6.5
(StateSync flags), §3.8.1 (`change-timeout-ms`), §12 (naming), §14/§15.3/§15.6
(bookkeeping of what's decided vs. still to implement in code).

One follow-on item spun off into its own note during this discussion:
docs/clipboard/audio-endpoint-identity.md (stable audio-endpoint identity
across reconnects — still open, not resolved here).

Original open questions, now closed:
- [x] **Handshake initiation** — Service always initiates, on every fresh
      transport it obtains (live arrival or bootstrap enumeration alike);
      Pod only ever answers (§3.4, §16.2)
- [x] **`tools/protocol-gen/`** — direction-split ID ranges
      (`0x01-0x7F` Service→Pod, `0x81-0xFF` Pod→Service) and append-only ID
      allocation ratified as generator conventions (§16.1); the schema +
      generator itself still needs building
- [x] **`GestureStart`/`GestureEnd`** — renamed `ChangeStart`/`ChangeEnd`;
      brackets any Pod-originated change, drag or discrete tap alike (§3.6,
      §16.3); timeout setting renamed `change-timeout-ms` (§3.8.1)
- [x] **`StateSync` audio-availability flag** — existing `Paired` /
      `AudioAvailable` bits confirmed sufficient for every link-status
      transition (§6.5)
- [x] **`state.json` schema fields + migration** — `SchemaVersion` split into
      `Major.Minor`; minor bumps self-heal in Service at startup (additive
      only), major bumps are migrated by the (not yet built) installer,
      fail-fast/quarantine remains the fallback (§3.7)

Also decided along the way, not on the original list: frame size stays 64
bytes but transfers are never zero-padded (§16.1); `HandshakeRejected`
carries the Service's expected version so the Pod can tell which side needs
updating (§16.2); a new `AudioName` message carries the paired endpoint's
alias + flow so the Pod can show what it's driving (§16.4); Service-down
detection uses USB suspend/resume plus a lazy send-timeout check instead of
a heartbeat, so no periodic Service→Pod traffic exists at all (§16.5).

**Implemented (2026-09-13):** `Contracts/Protocol/ControlMessages.cs`,
`PodLink`, `AurisPair` now follow the v1 catalog (still hand-written — the
`tools/protocol-gen/` generator is not built). The `state.json` Major.Minor
versioning is still not implemented (src/Auris.Service/CLAUDE.md §15.6).

**Both sentences above have since come true, noted 2026-09-21** (left in
place as the dated record they are). The generator exists
(`tools/protocol-gen/generate.py`) and emits `ControlMessages.g.cs` and
`generated/auris_protocol.h`; `state.json` is at Major.Minor 2.2. The one
thing the generator still does not do is enforce append-only IDs — it
checks direction ranges, duplicate IDs and duplicate names, but nothing
records a retired ID (src/Auris.Service/CLAUDE.md §16.1).
`AudioName`'s wire *encoding* (UTF-8 alias, `Flow` byte values) is still
provisional — src/Auris.Service/CLAUDE.md §15.3.

**Amendment (2026-09-13, later, same day):** confirmed by the user — `AudioName`
is also re-sent when the paired endpoint's saved name is changed while it
stays paired (`set-name --endpoint`), not just on re-pair. Folded straight
into src/Auris.Service/CLAUDE.md §16.4 as decided, not left in the
provisional table.

**Amendment (2026-09-13, from the debug-bridge-virtual-pod discussion):**
`Handshake`'s payload changed again — `Serial` removed (it lives only at the
discovery/descriptor layer, real and virtual alike, not in the handshake
itself) and replaced with a new `FirmwareVersion` field alongside
`ProtocolVersion`. See docs/clipboard/debug-bridge-virtual-pod.md and
src/Auris.Service/CLAUDE.md §16.1/§16.2.
