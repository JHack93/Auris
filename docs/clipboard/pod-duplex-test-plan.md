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

## Phase 5 — PASSED on hardware (2026-09-19)

Run with a dedicated load build (`-DPOD_LOAD_TEST=ON`, `src/core1/interaction_sim.c`): cycle gap
0 ms, 24-step drags at 5 ms, against an external feed at 20 ms and then 5 ms. A separate binary
rather than a runtime switch, because a runtime one would mean extending the wire format for a test
harness; the two builds differ by exactly one block of constants. The pacing is **~170× the gesture
rate of the baseline build** and well beyond anything a finger can produce — which is the point: it
measures headroom, not realism.

| Run | Condition | Frames (out/in) | Violations |
|---|---|---|---|
| 0 | baseline pacing, to validate the checker | ~150 | 0 |
| 1 | load pacing, no external feed | ~36 000 / 2 728 | 0 |
| 2 | duplex, 20 ms feed | ~25 000 / 2 799 | 1 orphan + 39 race |
| 3 | duplex, 5 ms feed | ~36 500 / 6 685 | 0 |
| 4 | duplex, 5 ms feed, with ring high-water marks | ~48 000 / 7 592 | 0 |

**Nothing was ever dropped between the two ends.** Across ~145 000 frames the bracket structure
never broke, no volume step was ever a multiple of 800, and mute never repeated.

**The headline number is `P1/0`.** The Core 1 → Core 0 intent ring peaked at **one slot of sixteen**
over a 271 s saturated run; the injection ring never left zero. That is not "no overflow observed" —
it is a measured margin of 16×, under a load that cannot occur in use.

**What that actually reveals is where backpressure lands.** Ring overflow is not merely rare on this
path, it is close to unreachable: Core 0 drains an intent into the TX queue faster than Core 1 can
produce the next one, so depth never accumulates in the ring. Congestion moves downstream and dies
in the **TX queue** instead — which is exactly where the only drops of the whole campaign appeared.
So §3.5's open overflow-policy question is much narrower than it looked: for the intent ring it is
close to theoretical, and the queue's own drop-newest policy is the one that has real consequences.

Honest limits of that claim: the peak is sampled from the producer's side (`tail` can only advance
underneath it), so it can understate but never overstate — conservative in the right direction. And
the **injection ring's 0 is untested rather than proven**: injections only arrive from manual bench
commands, and none were sent during these runs.

**Two instrumentation gaps this phase exposed, both now fixed:**

- **Instantaneous ring occupancy could not answer the question it was added for.** `RNG` read `0/0`
  for entire runs, because the screen samples on its tick and a ring that fills and drains between
  two ticks is invisible to it. Peaks are now tracked inside `event_ring_push` itself. Row 9 is now
  `R<live>/<live> P<peak>/<peak> D<drops>`.
- **A refused push was counted nowhere.** Every call site does `(void)event_ring_push(...)`, so a
  dropped intent could only ever be inferred from a gap on the wire — the same blindness the TX drop
  counter was added to remove. Now counted, and **saturating**: a wrap would have shown a
  catastrophic ring as clean and turned the row's red highlight back off.

### The echo-filter race, measured for the first time

Service's suppression window cannot be airtight, because Service decides when `ChangeStart` arrives
while a `StateSync` sent moments earlier is already on the wire — decision and frame separated by
the link itself. That was the *reasoning* behind commit `f33c382` (Service suppresses so as not to
spam; the Pod filters so as to stay correct). Phase 5 turned it into a measurement.

At a zero cycle gap the window is maximal, and the bench's own suppression is not enough: of 917
delivered external syncs, **54 landed inside a Pod bracket anyway (5.9%)**. Every one was caught by
the Pod's per-field filter — visible as the Pod stepping from its own value rather than the fed one,
off by exactly the feed's 500 step.

This also had to be taught to the checker, in two layers, and the second layer is the interesting
one: modelling "a confirmation landing mid-bracket is not adopted" removed most of them, but not
all, because **the Pod opens its bracket before its `ChangeStart` reaches the host**. A sync sent
inside that flight time is filtered by the Pod while the bench still believes the gap is open. That
residual is the same race one layer down and cannot be modelled away from the host side either — so
the checker classifies it (156 in the final run) rather than pretending it away. A checker that
silently absorbed them would have been hiding the very evidence the phase produced.

### The dead-host drop budget is a *frame* budget, not a time budget

Phase 6 recorded `DRP 0` after a host kill and concluded the 2026-09-18 overflow mode was
"structurally out of reach rather than merely unobserved", because cutting the session at 1 s keeps
the backlog under the 16-slot queue. **That held only at baseline pacing.** Killing the bench during
a load run produced **135 drops**: at ~164 frames/s, one second of undetected dead host is ~150
frames, and the queue overflows nine times over.

The bound is not 16 slots against one second. It is 16 slots against *one second × the gesture
rate*. Nothing is broken — discarding frames aimed at a host that no longer exists is correct, and
the next session opens with a handshake and a full `StateSync` — but the guarantee as written is
conditional on a gesture rate nobody stated. `src/Auris.Service/CLAUDE.md` §16.5's accepted trade
should say so.

**Decided (user, same session): both.** Row 6 now reads `DRP <this session>/<since boot>`, the session
count zeroed alongside the TX flush on `HandshakeRequest`. Keeping only one was rejected in each
direction for the same reason: since-boot alone cannot say whether the *current* session is healthy
(a fresh session opened here displaying `DRP 135`), while a reset-on-`Handshake` counter alone would
have zeroed the dying host's drops at precisely the moment anyone reads them — after reconnecting —
and this finding would not exist. "Lifetime" is since boot, not flash-persisted.

### Counter overflow audit (prompted during this phase)

Every counter that feeds a decision is a `uint32_t` **difference**, and unsigned difference
arithmetic is wrap-immune while the measured interval is shorter than the 49.7-day wrap: `STL` →
the 1000 ms `SERVICE_UNAVAILABLE` threshold and §2.8's 502 ms waits, `tx_pending` → the same waits.
`confirm_seq` is only ever tested with `!=`, never ordered, so a wrap is harmless. The vulnerable
kind is a counter that *accumulates* and is then thresholded — of those, only the two added in this
phase were narrow enough to matter, and both now saturate. `UP` was display-only but wrapped at 49.7
days, reading as a reboot that never happened on the one row whose job is reboot detection; it now
comes off the 64-bit µs clock.

The asymmetry worth keeping: a saturating counter degrades to under-reporting a disaster, a wrapping
one can report a disaster as perfect health. Only the first belongs in a diagnostic.

### Original plan for this phase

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
| host died silently | `LNK NO SVC` — conditional, see the note below the table |

**The last row stopped being unconditional when the interaction simulator was removed** (2026-09-19, after this phase passed). It held here because the simulator emitted a gesture every 3 s, so a frame always went unacknowledged within one cycle and the stall clock had something to run against. With Core 1 cleared, nothing is emitted unprompted, so a host killed without `ServiceStopping` leaves the Pod at `LNK ACTIVE` indefinitely — the reading that made this phase's table complete now needs a gesture to appear. Until touch exists, an idle `ServiceStopping` and an idle silent kill differ only by `LNK WAIT` vs `LNK ACTIVE`, both showing `PND 0 STL 0`.

Still expected behaviour rather than a defect, and narrower in production than on the bench: a forced kill without `ServiceStopping` is mostly an OS-shutdown event, and a bus-powered Pod loses power at that moment anyway. Worth writing down only because the panel is read most carefully in exactly the situation where this misleads.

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
a transport until that session's `Handshake` has arrived. **Done 2026-09-21**, in `PodLink`'s read loop —
together with the Service-side handler for `ResyncRequest` itself, which the firmware had been sending
since 2026-09-19 to a dispatcher that answered it with "unexpected message" and a `Warning`.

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
