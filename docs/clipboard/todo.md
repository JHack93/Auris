# Service topics — to-do

Wraps the individual clipboard topics into one ordered list. Update this file
(reorder, re-prioritize, strike items) as topics get picked up or dropped —
it's clipboard too, not a frozen plan.

| # | Topic | Priority | Why this order/priority |
|---|---|---|---|
| 3 | [decided-not-implemented](decided-not-implemented.md) | **P2 — medium** | Five of six items done (2026-09-14): exclusivity, output mode, parser schema, single-instance guard, service name, and the settings catalog (built out further than scoped, with Nexus's future needs in mind — see the file). Only the install story (virtual service account, ACLs, Event Log source) is left, and it's the one item that matters for running the service for real outside `dotnet run`. |
| 5b | [debug-bridge-virtual-pod](debug-bridge-virtual-pod.md) (Bulk channel only) | **P3 — deprioritized** | Everything else in this topic is confirmed/done (2026-09-14). The reserved Bulk data channel on the debug pipe is real work (full parallel mirror of the USB Bulk pipe), explicitly deferred to its own session rather than decided in passing. |
| 9 | [audio-live-hardware-tests](audio-live-hardware-tests.md) | **P3 — postponed by user** | Unplug/rename/port-move/driver-update checks with real devices while the service runs. Logic already tested over the native seam. |
| 5 | [winusb-backend](winusb-backend.md) | **P2 — unblocked 2026-09-18** | Implemented (2026-09-13), and no longer blocked: real firmware now enumerates, binds WinUSB driverlessly and round-trips the protocol (`pod-usb-composite-template.md`). VID/PID and interface GUID are settled and burnt into hardware. What's left is running Service's *own* backend against the device — the bench proved the path, not Service's code on it. Two host-side WinUSB traps found the hard way are written up in the topic file; Service already avoids both. |
| 10 | [pod-duplex-test-plan](pod-duplex-test-plan.md) | **P2 — next up for Pod** | Phase plan for testing the Pod as a real duplex peer: unsolicited external-change feed and post-`ChangeEnd` resync, which nothing exercises today. Phase 3 is the one that turns the open pending-state visualization decision (`src/Auris.Pod/CLAUDE.md` §4.5/§8) from taste into evidence. Phase 5 is gated on deciding an observability channel first. |
| 6 | [pod-disconnect-race-tests](pod-disconnect-race-tests.md) | **P2 — medium** | Known test gap, flagged by the user (2026-09-13), deliberately deferred rather than skipped: disconnect mid-handshake, mid-change-bracket, mid-send. No design question, just work not yet done. |
| 7 | [logging-diagnostics](logging-diagnostics.md) | **P3 — low** | Polish — Event Log sink and STOP_PENDING checkpoints improve observability/SCM behavior but block nothing else. |
| 8 | [open-questions-misc](open-questions-misc.md) | **P3 — low** | Small open questions expected to be absorbed into whichever topic above they touch, rather than needing their own session. |
