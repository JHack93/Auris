# Debug bridge + Virtual Pod

Lets Pod-handling logic be developed/tested before real firmware exists.
**Built (2026-09-13)** — see src/Auris.Service/CLAUDE.md §15.1/§15.2/§15.5 for
where it lives and how to run it. Its three provisional choices (§15.3) were
confirmed as-is on 2026-09-14 — see below; only the deprioritized Bulk-channel
question remains genuinely open.

See: src/Auris.Service/CLAUDE.md §6.2/§6.3/§6.6 (state model), §9/§9.1
(debug bridge + Virtual Pod command catalog), §16.1/§16.2 (Handshake payload
and timeout — this discussion also corrected the real-hardware protocol, not
just the debug bridge), §10.3 (ACL), §14, §15.

Resolved (2026-09-13):
- [x] Virtual Pod v1 is a console REPL, launched by hand from the developer's
      own terminal — Service never spawns it (§9); command catalog is in
      §9.1
- [x] Debug pipe: second named pipe, **message-mode**, ACL restricted to the
      launching user (§10.3); the exact name is still provisional (see
      "To discuss" below — implemented as a fixed suffix, not confirmed)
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
      from `Handshake` entirely; `Handshake` carries `ProtocolVersion` +
      `FirmwareVersion` (§16.1/§16.2)
- [x] **State model naming pass (§6.2/§6.3/§6.6)**
- [x] Debug-pipe client protocol logic lives in its own shared library, used
      by both the interactive console host and automated tests directly

Built (2026-09-13):
- [x] `tools/debug/Auris.VirtualPod.Client` (shared library) and
      `tools/debug/Auris.VirtualPod` (console REPL, §9.1 catalog)
- [x] `DebugPipePodDiscovery` / `DebugPipePodTransport`
- [x] Compile-time exclusion via `AURIS_DEBUG_BRIDGE` (`Directory.Build.targets`;
      verified absent from the Release binary). Narrowed to `Debug` only on
      2026-09-21, when `Dev-Release` was added (§18.3): the bridge is bring-up
      instrumentation, not part of the developer surface shipped to a real
      machine, so it is not implied by `AURIS_DEV_TOOLS`.
- [x] Tests: VID/PID mismatch never surfaced; malformed preamble closed;
      handshake timeout uses the bridge's own value (and a late Handshake
      recovers); connection loss for several independent Pods; duplicate
      serial rejected without disturbing the first; full discovery →
      handshake → pairing → `AudioName`/`StateSync` → external change → echo
      suppression over the real byte path; `ServiceStopping` on shutdown; the
      REPL itself driving the service, and exiting when the service dies
- [x] Manual smoke run: real `Auris.Service.exe` + `Auris.VirtualPod.exe` —
      found and fixed two bugs the automated tests had missed, both now
      covered: a leading byte-order mark on piped console input made the
      first typed command unrecognized (`VirtualPodCommand.TryParse` now
      strips it); the REPL's "async" console read actually blocked its
      thread, so it never noticed the service disappearing until the next
      line was typed (`VirtualPodRepl.ReadLineAsync` now races it against
      `connection.Disconnected` properly). Also surfaced an unrelated,
      pre-existing echo-suppression bug in `AurisPair` — see
      src/Auris.Service/CLAUDE.md §15.2 ("Echo suppression"); not specific to
      the debug bridge, would have affected the real WinUSB path too.

Confirmed (2026-09-14), moving these out of provisional status in
src/Auris.Service/CLAUDE.md §15.3:
- [x] Preamble byte layout (`VID u16 LE, PID u16 LE, len u8, serial UTF-8`) —
      confirmed as-is, no concrete problem with it
- [x] Debug pipe name as a fixed suffix of the command pipe name
      (`<pipe>.VirtualPod`) rather than one global constant — confirmed as-is;
      it's dev/debug-compile-only tooling, excluded from Release, so the
      collision-avoidance reasoning is enough on its own
- [x] `VolumeChanged <level>` takes the raw wire value (basis points), per
      the "literal 1:1" rule — confirmed as-is. Reasoning: translation from a
      human-facing percentage to wire units belongs wherever a person actually
      touches the control — the Pod's touchscreen firmware today, potentially
      Nexus later — never in the debug bridge itself, which exists to exercise
      the wire protocol directly and should send exactly what real firmware
      would send. The REPL is effectively developer-only tooling, which favors
      raw units over ergonomics anyway.

Still open:
- [ ] Whether/how to mirror the reserved Bulk data channel (root §5.3) on the
      debug pipe. **Explicitly deprioritized (2026-09-14)**: it needs to be a
      fully parallel channel mirroring the real USB Bulk pipe, not a detail to
      decide in passing — a dedicated discussion when Bulk-channel work
      actually starts, not before. Nothing about the current debug-bridge code
      blocks adding it later (it would be a separate pipe/interface pair, not
      threaded through the existing Interrupt-channel logic).
- [ ] Whether Virtual Pod grows a GUI beyond the console REPL (§14/§9) — not
      decided, not urgent
- [ ] Actual `VendorId`/`ProductId` values for Auris Pod — hardware bring-up
      decision; placeholder `0x1209:0x0001` for now, see
      docs/clipboard/winusb-backend.md
