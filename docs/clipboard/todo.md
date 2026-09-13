# Service topics — to-do

Wraps the individual clipboard topics into one ordered list. Update this file
(reorder, re-prioritize, strike items) as topics get picked up or dropped —
it's clipboard too, not a frozen plan.

| # | Topic | Priority | Why this order/priority |
|---|---|---|---|
| 1 | [protocol-design](protocol-design.md) | **P1 — critical** | Blocks both the WinUSB backend (handshake, message shapes) and the debug bridge (speaks the real protocol). Needs a discussion session, not just coding — start it early so it isn't the thing everything else waits on. |
| 2 | [debug-bridge-virtual-pod](debug-bridge-virtual-pod.md) | **P1 — high** | Once the protocol is settled, this is what lets Pod-handling logic (and the protocol itself) be exercised with zero real hardware — matches the Service→Pod→Nexus dev order, since firmware likely isn't ready yet. Higher practical value right now than the real WinUSB backend. |
| 3 | [decided-not-implemented](decided-not-implemented.md) | **P2 — medium** | No design debate needed, decisions already made — pure implementation, low risk, independent of everything else. Includes items that matter for running the service for real (single-instance guard, service account/install story), so worth clearing before relying on it day-to-day. Can be done in parallel with anything above. |
| 4 | [core-audio-backend](core-audio-backend.md) | **P2 — medium** | Independent of the Pod protocol entirely (pure Windows Core Audio work) — can start any time, but only pays off once there's a real Pod side (debug bridge or WinUSB) to pair it with. |
| 5 | [winusb-backend](winusb-backend.md) | **P2 — medium** | Needs protocol-design settled first (#1). Lower urgency than the debug bridge (#2) since the debug bridge covers development/testing needs without real hardware in the meantime. |
| 6 | [logging-diagnostics](logging-diagnostics.md) | **P3 — low** | Polish — Event Log sink and STOP_PENDING checkpoints improve observability/SCM behavior but block nothing else. |
| 7 | [open-questions-misc](open-questions-misc.md) | **P3 — low** | Small open questions expected to be absorbed into whichever topic above they touch, rather than needing their own session. |
