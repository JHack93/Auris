# Pod↔Service protocol design

Needs a joint discussion before building anything here — nothing in this
area should be decided unilaterally (see feedback memory
`feedback-protocol-decisions`). Current code is compile-only placeholder,
explicitly not an agreed design.

See: src/Auris.Service/CLAUDE.md §3.6, §6.5, §14, §15.3; root CLAUDE.md §5.4.

Open questions to bring to the user, with pros/cons, when this starts:
- [ ] **Handshake initiation** — who starts it; how a Pod already connected
      before Service start gets re-handshaken
- [ ] **`tools/protocol-gen/`** — YAML schema + Python generator emitting a
      packed C header (Pod) and matching C# types (Contracts); currently
      hand-written placeholder types stand in for this
- [ ] **`GestureStart` / `GestureEnd`** — working names only; exact wire
      encoding, and the sliding-timeout duration for echo suppression (§3.6)
- [ ] **`StateSync` audio-availability flag** — exact field/encoding for the
      "paired but audio disconnected" case (§6.2, §6.5)
- [ ] `state.json` schema fields + a real migration mechanism (today's v1
      schema is provisional, no migration path defined)
