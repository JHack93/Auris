# Debug bridge + Virtual Pod

Lets Pod-handling logic be developed/tested before real firmware exists.
Nothing under tools/debug/ exists yet.

See: src/Auris.Service/CLAUDE.md §6.2/§6.3/§6.6 (state model), §9/§9.1
(debug bridge + Virtual Pod command catalog), §16.1/§16.2 (Handshake payload
and timeout — this discussion also corrected the real-hardware protocol, not
just the debug bridge), §10.3 (ACL), §14, §15.6.

Resolved (2026-09-13):
- [x] Virtual Pod v1 is a console REPL, launched by hand from the developer's
      own terminal — Service never spawns it (§9); command catalog is in
      §9.1
- [x] Debug pipe: second named pipe, **message-mode**, ACL restricted to the
      launching user (§10.3), name is a hardcoded constant
- [x] Each Virtual Pod instance requires a `--serial` CLI arg (no default) —
      supports true multi-Pod testing (root §4.5) without silent collisions
- [x] Discovery sequence mirrors real USB exactly: a pre-handshake preamble
      on the debug pipe carries `VendorId`/`ProductId`/serial (the descriptor
      analog, §3.2) and is stripped by `DebugPipePodDiscovery` before
      `PodLink` ever sees real protocol traffic — not a member of the
      `Auris.Contracts` catalog. Both discovery sources validate
      VendorId/ProductId identically before ever raising a discovery event —
      a mismatch is invisible, not an error state (§9)
- [x] Handshake reply is never auto-sent — the operator types it manually at
      the REPL, same as every other Pod→Service message; a future GUI could
      automate this (still open, see below)
- [x] Handshake timeout is a transport-level property assigned by the
      constructing discovery source (the "factory"), not one global value —
      real hardware uses the deployment-config value, the debug bridge uses
      its own separately configurable ~10-minute default (§16.2)
- [x] Connection loss is detected event-driven (broken pipe read/write),
      surfaced as the same `IPodDiscoverySource` loss event real USB removal
      raises — no distinction between graceful exit and a killed process
- [x] **Protocol correction (affects real hardware too):** `Serial` removed
      from `Handshake` entirely — it's a hardware-identity fact, not a
      handshake-negotiated one, and belongs only at the discovery/descriptor
      layer for both backends. `Handshake` now carries `ProtocolVersion` +
      new `FirmwareVersion` (Major.Minor.Patch, 3 bytes) — needed later for
      the (undesigned) firmware-update-required decision, not just display
      (§16.1/§16.2)
- [x] **State model naming pass (§6.2/§6.3/§6.6):** short canonical names for
      every Pod/Audio state, a new `Handshaking` Pod state for the
      discovered-but-not-yet-handshaken window, and AurisPair's own state
      reframed as just `ChannelState` (`Operational`/`Suspended`) +
      `IsChangeInProgress` — not a Pod-state × Audio-state combinatorial
      product. Pod/Audio composite states (`Paired`, `PairedAudioUnavailable`,
      `Active`) are derived by reading the other link's fact through the
      AurisPair reference, never duplicated
- [x] Debug-pipe client protocol logic lives in its own shared library, used
      by both the interactive console host and automated tests directly —
      the "no auto-behavior" rule is the console host's UX choice, not a
      library limitation

Still open:
- [ ] Whether/how to mirror the reserved Bulk data channel (root §5.3) on the
      debug pipe — **paused, explicitly deferred mid-discussion**, do not
      decide without revisiting
- [ ] Whether Virtual Pod grows a GUI beyond the console REPL (§14/§9) — not
      decided
- [ ] Actual `VendorId`/`ProductId` values for Auris Pod — hardware bring-up
      decision, not decided here; see docs/clipboard/winusb-backend.md
- [ ] `tools/debug/` console tool + shared client library: not built yet
- [ ] `DebugPipePodDiscovery`/`DebugPipePodTransport`: not built yet
- [ ] Compile-time exclusion via `AURIS_DEBUG_BRIDGE` (§9): decision
      unchanged from before this session, still to implement

Test coverage needed once the above is built (not just manual REPL sessions):
- [ ] VID/PID validation: a mismatched preamble never surfaces as a
      discovered Pod (mirrors "a mouse got plugged in" for real hardware)
- [ ] Handshake timeout expiry behavior, both backends' configured values
- [ ] Connection-loss detection (clean `exit` and an abrupt kill alike)
- [ ] Full discovery → handshake → pairing → `StateSync` flow driven over the
      *real* debug-pipe byte path (via the shared client library), not just
      the existing in-process fake `IPodTransport`
- [ ] Mock-audio feedback loop: change the simulated audio endpoint from
      "elsewhere" (not via the Pod) while paired and confirm `StateSync`
      reaches the debug-pipe client correctly; change it from the Pod
      (bracketed `ChangeStart`/`ChangeEnd`) and confirm echo suppression
      holds during the gesture with exactly one resync after
