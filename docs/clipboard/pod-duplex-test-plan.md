# Pod duplex testing — phase plan for the next sessions

Written 2026-09-19, after the USB layer rebuild was hardware-confirmed
(`pod-usb-composite-template.md`, `src/Auris.Pod/CLAUDE.md` §2). One phase per
session-sized chunk, each with its own pass criteria, so progress doesn't depend
on remembering where the last one stopped.

## What this is actually testing

Everything confirmed so far is **half-duplex in practice**: the Pod talks, the
bench listens, and the bench only ever speaks when a human types a command. The
Pod has never seen a Service that produces traffic of its own.

Two distinct generators are missing from `tests/Auris.PodTestBench/`, and they
are *not* the same mechanism — they exercise different branches of
`src/Auris.Service/CLAUDE.md` §3.6:

- **Generator A — external-change feed.** Simulates the audio endpoint being
  manipulated by *something else* (another app, Windows' own mixer). Unsolicited
  `StateSync`, on its own schedule, unrelated to anything the Pod is doing. This
  is §3.6's "normally, Windows-side changes flow straight through" path.
- **Generator B — post-`ChangeEnd` resync.** The single authoritative `StateSync`
  Service sends the moment echo suppression lifts, read from the settled real
  value. This is the closing half of a Pod-driven edit.

A faithful bench must also model the **suppression window** between them: during
a bracket, real Service sends the Pod nothing at all, and an external change
landing in that window only becomes visible at the final resync (§3.6, an
explicitly accepted tradeoff). So Generator A must go quiet while a bracket is
open and fold its pending value into Generator B's resync — otherwise the bench
is testing a Service that doesn't exist.

## The observability constraint — read before planning any phase

The Pod is close to opaque. No display, no UI, no logging: the vendor-class
descriptor set has no CDC (`src/Auris.Pod/CLAUDE.md` §2), and UART/RTT is not
wired (§6.6, §7). There are exactly two windows into firmware state:

1. **The inference channel.** The interaction simulator steps from the
   *Service-confirmed* mirror, so the starting value of the next bracket reveals
   what the Pod's mirror holds. Cheap, needs no new code, and enough to answer
   "was that `StateSync` applied?" — but it only reports after the next 3-second
   cycle, and only reports volume/mute, nothing else.
2. **Frame traffic itself** — what the Pod sends, and whether it sends anything
   it shouldn't.

Not observable today: link state, ring occupancy, and the TX drop counter
(`auris_link_tx_dropped()`, §2.4) — which matters, because the one firmware bug
found on hardware so far *was* a dropped frame, diagnosed by inference rather
than seen. Phases 1–4 are designed to need nothing beyond the two channels
above. Phase 5 is where that stops being true.

## Results so far (2026-09-19)

**Phases 1, 2, 3 and 4 are done and passed on hardware.** Both generators now exist in
`tests/Auris.PodTestBench/ServiceSimulator.cs` (`external`, `resync`, `diverge`,
`resync-delay`). In summary:

- **Matching resync** closes the loop and keeps it closed: mute alternates, volume continues
  across brackets, exactly one resync per `ChangeEnd` at ~1 ms, none during a bracket, no drift
  over six consecutive brackets. This is the first time the Pod has seen its own intent come
  back as truth.
- **Divergent resync**: the Pod adopts Service's value and discards its own, every time, for
  volume and mute alike. With mute deliberately flipped on every resync the Pod keeps asking and
  keeps being overruled, never insisting; switching divergence off closes the loop on the very
  next bracket with no lingering state.
- **External feed**: ~20 unsolicited `StateSync` messages over 17 s drew **no** response at all,
  which is a far stronger test of §3.6's non-negotiable no-echo rule than a single message.
- **External change during a bracket** is held, never sent, folded into the resync, and adopted
  in one step — no intermediate value ever reaches the Pod. This also covered the "manual change
  between the last delta and `ChangeEnd`" case, which arose naturally.
- **No resync at all** is already characterised by every pre-generator run: the Pod does *not*
  keep its own value, it reverts to the last confirmed one and re-asks. That is why mute sat
  pinned at 1 for a whole session before Generator B existed.

**The one finding that bears on a product decision — a resync that lands mid-gesture.** It does
not disturb the bracket in flight (Core 1 is inside the bracket and does not read the mailbox
during it, so frames stay well-formed), but at the first tick after `ChangeEnd` the Pod adopts
the late value and **silently discards the gesture it just finished**: a bracket ending at 4000
against a late resync of 800 resumed from 1600. Correct per root `CLAUDE.md` §5.1, and precisely
the case where optimistic display with silent reconciliation would read as broken to a user.
This is the behavioural evidence Phase 3 was meant to produce for the pending-state decision
(`src/Auris.Pod/CLAUDE.md` §4.5/§8) — it should be decided on this, not on taste.

Known limitation of that test: the delayed-resync timer is single-slot, so a new `ChangeEnd`
cancels a still-pending late resync and only alternate ones land. The finding holds from those
that did; the test is not exhaustive.

**Phase 1 is done and passed on hardware**, ahead of Generator A being built — the cases turned
out to be reachable by hand from the bench, so the generator is only needed for Phase 4's
suppression-window behaviour and Phase 5's sustained load. Passed: mirror adoption of volume,
mute and both; **no echo** in response to any `StateSync`; a 25-message burst where the final
value wins; and the `Paired`/`AudioAvailable` gate closing, staying closed, and reopening from
the newly fed value. Firmware detail: `src/Auris.Pod/CLAUDE.md` §2.7.

Three things that changed the plan rather than just ticking it off:

- **The observability question is decided**: an on-Pod debug screen, not the Bulk channel. A
  debug channel over USB is blind in the one case that most needs watching — the host being
  gone — and the Bulk pair would violate §2.3's channel exclusivity, introducing the contention
  it was meant to measure. The bench-side invariant checker below remains the complementary
  half.
- **Silence is now ambiguous across five states** — `ServiceStopping`, `HandshakeRejected`,
  orphaned, audio-unavailable, and service-died-silently all produce "the Pod stops emitting."
  Phases 4 and 6 cannot distinguish them without the screen, so the screen is a prerequisite for
  those, not a nicety.
- **Two firmware bugs were found**, both in code written for these phases rather than pre-existing:
  a state-ring overflow that could leave the mirror permanently wrong (fixed by making the mirror
  a mailbox, §3.3), and a stall clock that survived a session boundary and flushed the handshake
  reply (§2.7). The second was only reachable *because* a previous bench run had died with a
  frame in flight — a clean-boot test passes it.

**Harness note worth keeping**: the bench now timestamps its own output and flushes per line
(`TimestampedWriter`). Both were forced — .NET block-buffers redirected stdout, and a PowerShell
driver reading asynchronously only processes those events when its runspace is idle, so lines
read during a sleep all get stamped with the time the sleep ended. Both produced traces that
looked like the Pod had gone silent when it had not. Timing is evidence in these phases; it has
to be recorded at the point closest to the wire.

## `ResyncRequest` — all three paths confirmed on hardware (2026-09-19)

The gap this section previously listed as open is closed, and the two paths around it were
exercised in the same pass. Traces are throwaway; what they showed is here.

**Cancelled by a new `ChangeStart`** — `CYCLE_GAP_MS` dropped 3000 → 1000 so the idle gap falls
*below* the 2000 ms wait, then `resync off` so nothing inbound could disarm the request instead.
35 s, ~16 consecutive brackets, every `ChangeEnd` followed by the next `ChangeStart` exactly
1000 ms later: **zero `ResyncRequest` frames**. None landed mid-bracket either, so the field
filter never had to act as the backstop. Note this is an A/B across two flashes rather than two
runs of one binary — with the gap at 1000 ms the *firing* path is unreachable, because the only
ways to keep the Pod quiet for 2 s (clearing the flags, `ServiceStopping`) either disarm the
request via the inbound `StateSync` or drop the link out of `ACTIVE`, so `check_resync_due`
cannot run. The constant was the only source change between the two builds.

**Fires and is answered** — gap back to 3000, `resync off`. The request goes out at `ChangeEnd`
+2000 ms to the millisecond, one per unconfirmed bracket, answered in ~1 ms. The recovery
recovers rather than merely happening: volume **continues** across brackets (4000 → 4800 → …
→ 8000) and mute alternates, where every pre-`ResyncRequest` run restarted from a stale base each
cycle.

**Fires and is ignored** — same, plus the new `answer-resync off`, which models a Service still
reading the pipe (so nothing stalls and §16.5 never triggers) whose answer is lost or never
produced. 33 s, 6 brackets: **exactly one request per `ChangeEnd`, never a retry**. §2.7's "asked
once, not repeatedly" is once per *arming*, and only a new `ChangeEnd` re-arms — a once-per-gesture
question, not a drumbeat. The Pod stays fully live, brackets well-formed, no `SERVICE_UNAVAILABLE`,
no silence, while its mirror stays pinned at the last confirmed value forever: every drag restarts
at 800, every toggle re-asks for the same value. Six gestures, zero net effect.

**Why that last one matters beyond passing.** It is *not* one of the five look-alike silent states
— it is harder to spot, because from the host the Pod looks perfectly healthy. Every gesture is
silently reverted and the Pod has no way to say so: it asked, got nothing, and correctly refuses to
invent truth. No firmware fix exists, because there is no truth to display. So this is the second
independent piece of evidence (with the mid-gesture resync finding above) that the unanswered case
needs a **user-visible** outcome, not only a protocol-correct one — feeding
`src/Auris.Pod/CLAUDE.md` §4.5/§8's pending-state decision.

**Incidental, worth keeping**: a request armed by the *previous* bench process's last bracket
arrived at the next one and was answered before the `Handshake`. The Pod cannot tell the host
restarted (§2.4), so a pending request survives the host process boundary — a fresh Service can
receive a request for a session it never had.

**Harness reading note**: the bench's `> ` prompt consumes the timestamp of the line it shares, so
a frame printed on a prompt line carries the prompt's stamp, not its own. Read timings from
unshared lines only.

## `Unanswered` built and confirmed (2026-09-19)

The state specified in `src/Auris.Pod/CLAUDE.md` §2.8 is implemented and passed on hardware, in
three runs. What each showed:

- **Entry and retries**: request at `ChangeEnd` +251 ms, `UNANSWERED` +251 ms after that, second
  request in the same millisecond, then touch-driven requests at exactly 5 s and **no brackets at
  all**.
- **Holding the user's value**: with nothing ever confirmed, a later bracket resumed from 4800 —
  the previous gesture's endpoint plus one step — where the old firmware restarted from the
  confirmed 0 every time. This is the flick, gone.
- **Force-close**: a bracket still open when the verdict landed was cut short by a `ChangeEnd` the
  Pod emitted itself, remaining deltas swallowed, so Service's bracket machine is never stranded.
  Re-confirmed under the delivery-keyed timing, where it took real effort to reach: a 12-step drag
  was truncated after one delta at exactly +502 ms, and the ~11 further deltas plus Core 1's own
  `ChangeEnd` over the next 4.7 s were all swallowed — one `ChangeEnd` on the wire, no delta after
  it.

**Reaching that path is itself worth writing down**, since two plausible moves failed first.
Lengthening the bracket does nothing on its own: `CYCLE_GAP_MS` decides whether any bracket is open
when the verdict lands, and with the normal 3000 ms gap it never is. Shortening the gap is also not
enough, because brackets *alternate* — the one following an unconfirmed `ChangeEnd` is the 200 ms
discrete one, which closed **2 ms** before the verdict. It took a 300 ms gap, a 12-step drag, and
pinning the simulator to drags only.

**And the failure in between was the most reusable result of the day**: a drag built from plain
`sleep_ms()` calls totalling 4.9 s rebooted the Pod ~3 s in. Core 1's liveness counter only
advances at the top of its tick loop, and the shared watchdog pets only when *both* cores have
advanced (§3.4) — a core asleep in a long routine is indistinguishable from a wedged one. Any long
synchronous work has to beat while it runs; the flash-write path (§9.1) is the next place this will
bite.
- **Recovery**: with Service answering again, the *next touch* was answered, `UNANSWERED` cleared,
  brackets resumed after one idle gap, and volume continued from the confirmed value.

Two defects were found by these runs rather than by reading the code, both in the new work:

- **`ChangeEnd` re-armed unconditionally**, so each gesture discarded a question already in flight.
  A question due at 8.8 s was pushed to 12.0 s by one intervening bracket and only landed because a
  long bracket outlasted the wait — i.e. a user adjusting steadily could defer the verdict forever.
- **The timeouts were sized for a worst case that is observable**. 2000 + 1500 ms put the spinner
  3.5 s after a silent gesture, in a path a healthy Service answers in ~1 ms. Keying both waits on
  delivery (`auris_link_tx_pending()`) cut it to **502 ms** and made the
  `UNANSWERED`/`SERVICE_UNAVAILABLE` boundary structural rather than a comparison of two numbers.

Bench addition for all of this: `answer-resync on|off` — a Service that hears the question and
deliberately says nothing, which `resync off` alone could not model.

**Then the fork.** Phase 5 (sustained duplex load) is runnable today; Phases 4 and 6 are not,
and the reason is the same one that has shaped this whole plan: **five distinct states all
present as "the Pod stops emitting"** — `ServiceStopping`, `HandshakeRejected`, orphaned,
audio-unavailable, and service-died-silently. That was demonstrated concretely, not predicted:
after a forced kill it was impossible to tell from the host whether the Pod had entered
`SERVICE_UNAVAILABLE` or simply had its backlog flushed, because both look identical from
outside. The debug screen is what separates them, and it is now the highest-value next step
rather than a convenience. Its content is already known: link state, the `Paired`/`AudioAvailable`
flags, last inbound message, TX drop count, ring occupancy.

Worth doing alongside it: the **bench-side invariant checker**. The Pod's output is deterministic
— strictly nested brackets, exact 800 steps, mute alternating — so a dropped frame breaks an
invariant and can be caught mechanically instead of spotted by eye in a long trace. That makes
Phase 5's interesting failures visible without reading `auris_link_tx_dropped()`.

**What the bench can already do** (`tests/Auris.PodTestBench/ServiceSimulator.cs`):
`resync on|off`, `resync-delay <ms>`, `diverge <delta> [flip-mute]`, `diverge off`,
`external <interval-ms> [step]`, `external off`, `mid-bracket-probe <volume>`,
`answer-resync on|off`, plus the manual
`state-sync`/`set-volume`/`set-mute`/`audio-name`/`service-stopping`/`handshake-*` commands. Its
output is self-timestamped and flushed per line; drive it with a script rather than a pipe, since
a piped PowerShell string prepends a BOM and an async reader stamps lines with the time its sleep
ended.

**Not a testing task, but it now gates real work**: calibration settings are decided to travel as
one whole set over the Bulk channel (`src/Auris.Pod/CLAUDE.md` §9.2), which means the Bulk
channel and its pause protocol — with a dead-host timeout designed in from the start — are the
next substantial piece of protocol work after the screen.

## Phase 1 — External-change feed, outside brackets

**Adds to the bench**: Generator A. A command like `external on <interval-ms>`
that pushes a `StateSync` with a changing value on a timer, suppressed while a
bracket is open.

**Pass criteria**:
- The Pod's mirror tracks the fed value — the next bracket starts from it, not
  from the Pod's own last position.
- **The Pod emits nothing in response.** Not a `VolumeChanged`, not a bracket,
  nothing. `src/Auris.Service/CLAUDE.md` §3.6 calls this non-negotiable: "relax
  it even slightly and the echo loop this whole mechanism exists to prevent
  simply reforms one level up." Nothing tests it today, it is cheap to check,
  and it is expensive to get wrong.

**Can't reveal**: anything about timing or contention — this is the quiet case
by construction.

## Phase 2 — Post-`ChangeEnd` resync, matching value

**Adds to the bench**: Generator B, confirming the value the Pod actually asked
for. Silence during the bracket, one `StateSync` on `ChangeEnd`.

**Pass criteria**: the loop closes and stays closed — the mirror equals the
confirmed value, the next bracket continues from there, and no oscillation or
drift appears over several cycles.

**Why it matters even though it looks trivial**: it is the first time the Pod
has seen its own intent come back as truth, which is the whole premise of root
`CLAUDE.md` §5.1.

## Phase 3 — Post-`ChangeEnd` resync, divergent value

**Adds to the bench**: a mode where Generator B deliberately confirms something
*other* than what the Pod asked — as though Service clamped it, or another app
moved the endpoint during the gesture.

**Pass criteria**: the Pod adopts Service's value and discards its own. If it
keeps its own, root `CLAUDE.md` §5.1 is violated in firmware, not just in
theory.

**Why this is the highest-value phase**: pending-state visualization is still an
open product decision (`src/Auris.Pod/CLAUDE.md` §4.5/§8 — optimistic, in-flight
indicator, or timeout-driven hybrid). Right now that decision would be made on
taste. This phase produces the behavioural evidence to make it on fact: how
often divergence actually happens, how large it is, and how visible a correction
would be.

## Phase 4 — External change *during* a bracket

**Adds to the bench**: Generator A firing while a bracket is open — held back,
then folded into Generator B's resync, exactly as §3.6 specifies.

**Pass criteria**: the Pod shows no sign of the external change until
`ChangeEnd`, then adopts the merged outcome in one step. No intermediate value
ever appears.

**Why separately from Phase 1**: this is the case §3.6 explicitly accepts a
tradeoff on, and the accepted behaviour is "invisible until the resync." Worth
confirming the Pod side actually looks acceptable rather than assuming the
tradeoff reads well in practice — and this is the first phase where the answer
could reasonably change a product decision rather than just pass or fail.

## Phase 5 — Duplex under sustained load *(needs observability first)*

**Adds to the bench**: a continuous external feed plus continuous Pod brackets,
both running hard, for long enough to stress the TX queue (16 slots), the
cross-core rings (16 entries), and the 1 ms Interrupt endpoint in both
directions at once.

**Blocked on**: an observability channel. The interesting failures here are
dropped frames and ring overflow, and neither is visible today — the drop
counter can't be read, and ring overflow policy is still open
(`src/Auris.Pod/CLAUDE.md` §3.5). Running this phase blind would produce
"seemed fine", which is what the descriptor work already demonstrated is worth
very little.

~~**Decide first**: how the Pod reports internal counters~~ — **decided** (see the results section
above): an on-Pod debug screen, not a diagnostics message and not the Bulk channel. A debug channel
over USB is blind in the one case that most needs watching, the host being gone. The candidates
that were on the table here (a control-channel diagnostics message; UART/RTT per §6.6) are set
aside rather than pending.

What the screen shows is already known: link state, the `Paired`/`AudioAvailable` flags, last
inbound message, TX drop count, ring occupancy — plus, since §2.8, the trust level and whether the
last gesture was ever confirmed. Build it alongside the `Unanswered` spinner: both are the first
real consumers of the display and read the same state, so building them separately means building
the same plumbing twice.

## Phase 6 — PASSED on hardware (2026-09-19)

Run with the on-Pod debug screen in place, which is what made it runnable at all. **Every one of the
five look-alike silent states now reads differently on the panel** — the premise the whole screen was
built on:

| State | Reading |
|---|---|
| `ServiceStopping` | `LNK WAIT` |
| `HandshakeRejected` | `LNK REJECT` |
| orphaned | `LNK ACTIVE` + `FLG P0 A0 C0` |
| audio endpoint absent | `LNK ACTIVE` + `FLG P1 A0 C0` |
| host died silently | `LNK NO SVC` |

Case by case, with only what the run actually added:

- **`AudioName`** landed *mid-bracket* (between the 4th and 5th delta) and the bracket carried straight
  on and closed normally. Not one frame emitted in response. Screen showed `RX NAME` briefly — briefly
  because that row is "last inbound", and the gen-B resync overwrites it ~700 ms later. Worth knowing
  when reading the screen; a rare message flashes past.
- **Availability**, the cases deferred until the screen existed: all three readings distinct, and
  `Paired` alone did **not** re-enable emission, so the both-bits rule holds. Availability lost
  *mid-gesture* force-closed the bracket (the 5th delta swallowed, never sent) — an independent
  re-confirmation of that path under a trigger it had never been reached by, and under the
  delivery-keyed timing. On recovery the Pod stepped from Service's value, not its own stale one.
- **`ServiceStopping`**: `LNK WAIT` with `PND 0 STL 0` — nothing stalling, because the host is alive
  and said goodbye. That pairing of readings is the whole distinction from the kill case.
- **`HandshakeRejected`**: sticky, not a pause. Two bracket cycles passed during 18.9 s of silence and
  nothing was emitted; it re-armed only on a fresh `HandshakeRequest`, resuming from the confirmed
  value that survived the rejection.
- **Mid-session `HandshakeRequest`** (the §2.4 flush path, the 2026-09-18 bug's shape): fired with a
  bracket open and a delta already queued. **The reply reached the wire in ~1 ms and `DRP` stayed 0** —
  the bug does not reproduce, and a flush does not register as a drop.
- **Host killed without warning**: the kill landed in an idle gap, so the Pod could not begin to find
  out for ~3 s, until the next gesture went unanswered. §16.5's accepted trade made literally visible —
  an untouched Pod cannot notice its Service is gone. Then `PND` climbed, `STL` counted up, and at
  1000 ms `LNK NO SVC`. `DRP 0`: by cutting the session at 1 s the backlog never gets deep enough to
  overflow the 16-slot queue, so the 2026-09-18 failure mode is now structurally out of reach rather
  than merely unobserved.
- **Replug**: a genuine cold boot (`UP` back to 0, the Pod is bus-powered), same serial, four pipes,
  handshake immediately, mirror starting from 0, and no stale frame — a cable unplug raises a bus
  reset, so `auris_reset` clears the transport.
- **Orphan frame across a host restart, reproduced deliberately.** A *process* death is a different
  shape of "the host went away" from a cable pull: the device stays enumerated and one frame stays
  armed in the endpoint. Killed mid-bracket, device left plugged in, fresh bench opened onto it — the
  orphan `VolumeChanged` arrived **12 ms after the handle opened and before `HandshakeRequest` was
  even sent**, and the panel had been showing `PND 1` for the whole dead period. The simulator then
  ingested it and announced that dead session's value as its own authoritative state. Full write-up
  and the Service-side rule: `src/Auris.Service/CLAUDE.md` §16.2.

  **Method note, learned the hard way:** the first attempt asked for an unplug while the Pod was
  sitting with `PND 1` — which cleared the very condition under test. If the orphan frame is the
  target, the host must die and the cable must stay in.

**Three defects found, all in the mid-session `HandshakeRequest` path** — the one session boundary that
did not tidy up after itself. Fixed and re-confirmed the same day (`src/Auris.Pod/CLAUDE.md` §2.7):
the bracket survived the boundary so four deltas and a `ChangeEnd` landed in a session whose
`ChangeStart` was never sent; availability flags were not reset because `pod_state_set_link` exempted
`ACTIVE → ACTIVE`, letting the Pod emit to a Service that had told it nothing; and the new session's
opening `StateSync` was partly discarded because the stale bracket was still open. The regression run
shows complete silence across the boundary and a clean full bracket after it.

**One thing the Pod cannot fix, delegated to Service** (`src/Auris.Service/CLAUDE.md` §16.2): a frame
already handed to the endpoint when the old host died cannot be recalled — TinyUSB's device stack has
no abort API, and closing the IN endpoint to force it would reset the data toggle and make the host
silently drop the *next* packet, which is worse. So a new Service can receive one orphan frame ahead of
its `Handshake`. This is the mechanism behind the previously-unexplained incidental where a
`ResyncRequest` from a dead bench process was answered by the next one. Rule: discard inbound frames on
a transport until that session's `Handshake` has arrived.

**Harness lesson, and it came from the user.** The first 6.2 attempt walked through three states in one
run and then exited — unreadable, because the bench exiting drops the link, so by the time anyone looks
the Pod is in a *fourth* state. Panel-read tests need **one run, one state, held open** until the
reading is reported (`bench-hold.ps1`: applies its steps, then keeps stdin open and accepts further
commands from an inbox file, so a test can continue in the same session rather than re-enumerating).

### Phase 6 — Negative and lifecycle paths (original plan)

Individually small, worth one pass together. None are exercised today:

- `ServiceStopping` → Pod returns to `WAITING_HANDSHAKE`, stops emitting.
- `HandshakeRejected` → Pod stops emitting and stays stopped until a fresh
  `HandshakeRequest` re-arms it.
- Mid-session `HandshakeRequest` → the TX-queue flush path added after the
  2026-09-18 hardware bug (§2.4). Currently only ever hit at session start.
- `AudioName` → accepted and discarded without disturbing anything (no UI yet).
- Unplug/replug and host-process kill → the case where the Pod cannot tell the
  host is gone (§2.4). Confirm the backlog-then-flush behaviour holds, since
  that is exactly how the dropped-handshake bug originally surfaced.

## Ordering

1 → 2 → 3 → 4 in that order: each needs the previous generator working, and 3 is
where the product decision gets its evidence. Phase 6 can be slotted in
anywhere — it shares no machinery with the others. Phase 5 last, and only after
the observability question is decided, not before.
