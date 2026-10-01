# Service topics — to-do

Wraps the individual clipboard topics into one ordered list. Update this file
(reorder, re-prioritize, strike items) as topics get picked up or dropped —
it's clipboard too, not a frozen plan.

Reviewed 2026-09-30: several rows described work finished weeks earlier. Open
work comes first; finished topics are at the bottom, each one a candidate for
deletion (clipboard README: delete a file once its topic is done).

| # | Topic | Priority | Why this order/priority |
|---|---|---|---|
| 9 | [audio-live-hardware-tests](audio-live-hardware-tests.md) | **P2 — finding open** | Run 2026-10-01 on the installed Service: unplug, disable, rename, port move and service-account volume/mute all pass; the Realtek driver reinstall was declined. Left: **finding A**, where every live arrival loses the hardware lineage, so recognition falls back to `AdapterName`. Options are in the note. |
| 5 | [winusb-backend](winusb-backend.md) | **P3 — verified 2026-09-22** | Service's own backend ran end to end against the real Pod and passed every scenario (src/Auris.Service/CLAUDE.md §22). Left: the vetoed query-remove branch; findings 1–4 are fixed (4 confirmed on hardware 2026-10-01: an unplug ends as `ERROR_GEN_FAILURE` or `ERROR_NO_SUCH_DEVICE`), 5 is Pod-side. The service-account check was done by Auris Setup's first install. |
| 5b | [debug-bridge-virtual-pod](debug-bridge-virtual-pod.md) (Bulk channel only) | **P3 — deprioritized** | Everything else in this topic is confirmed/done (2026-09-14). The reserved Bulk data channel on the debug pipe is real work (full parallel mirror of the USB Bulk pipe), explicitly deferred to its own session rather than decided in passing. |
| 8 | [open-questions-misc](open-questions-misc.md) | **P3 — low** | Small open questions expected to be absorbed into whichever topic they touch, rather than needing their own session. |
| — | ~~[pod-duplex-test-plan](pod-duplex-test-plan.md)~~ | **done** | Campaign concluded: phases 1–6 passed on hardware by 2026-09-19. Kept, not deleted: it is the record of the results and firmware source cites it. |

Deleted 2026-09-30 once fully checked out (last version in commit `ff0bdc1`, e.g.
`git show ff0bdc1:docs/clipboard/logging-diagnostics.md`): `decided-not-implemented.md`
(every item built, the last being Auris Setup on 2026-09-22; its open part, the `state.json`
migration flow, belongs to `src/Auris.Setup/CLAUDE.md` §10) and `logging-diagnostics.md` (Event
Log sink and `STOP_PENDING` checkpoints built 2026-09-14; measuring the hints stays in Service §15.6).

Deleted 2026-10-01 once fully checked out: `pod-disconnect-race-tests.md` (all four races covered,
the WinUSB one by `WinUsbTransportRaceTests`, which found and fixed a real bug; regression-checked on
the real Pod). Last version: `git show 805462d:docs/clipboard/pod-disconnect-race-tests.md`.
