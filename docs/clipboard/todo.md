# Service topics — to-do

Wraps the individual clipboard topics into one ordered list. Update this file
(reorder, re-prioritize, strike items) as topics get picked up or dropped —
it's clipboard too, not a frozen plan.

| # | Topic | Priority | Why this order/priority |
|---|---|---|---|
| 1 | [protocol-design](protocol-design.md) | ~~P1~~ **done** | Decided and implemented (2026-09-13). Left: the `tools/protocol-gen/` generator. |
| 2 | [debug-bridge-virtual-pod](debug-bridge-virtual-pod.md) | **P1 — short discussion** | Built and tested (2026-09-13). Three provisional choices to confirm (preamble bytes, pipe name suffix, raw volume units), plus the paused Bulk-channel question. |
| 3 | [decided-not-implemented](decided-not-implemented.md) | **P2 — medium** | No design debate needed, decisions already made — pure implementation, low risk, independent of everything else. Includes items that matter for running the service for real (single-instance guard, service account/install story), so worth clearing before relying on it day-to-day. Can be done in parallel with anything above. |
| 4 | [core-audio-backend](core-audio-backend.md) | **P2 — medium, design decided** | Design fully decided (2026-09-13) — see src/Auris.Service/CLAUDE.md §17 (identity), §3.3/§3.14 (backend/deferred refinement). Remaining work is pure implementation + hardware verification against the Logitech G635/G633s. Independent of the Pod protocol entirely; pays off immediately since Virtual Pod can already drive a paired endpoint. |
| 5 | [winusb-backend](winusb-backend.md) | **P2 — blocked on hardware** | Implemented (2026-09-13), unverified without firmware. Needs the real VID/PID and MS OS 2.0 interface GUID decisions, then bring-up verification. |
| 6 | [pod-disconnect-race-tests](pod-disconnect-race-tests.md) | **P2 — medium** | Known test gap, flagged by the user (2026-09-13), deliberately deferred rather than skipped: disconnect mid-handshake, mid-change-bracket, mid-send. No design question, just work not yet done. |
| 7 | [logging-diagnostics](logging-diagnostics.md) | **P3 — low** | Polish — Event Log sink and STOP_PENDING checkpoints improve observability/SCM behavior but block nothing else. |
| 8 | [open-questions-misc](open-questions-misc.md) | **P3 — low** | Small open questions expected to be absorbed into whichever topic above they touch, rather than needing their own session. |
