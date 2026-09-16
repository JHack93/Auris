# Pod anti-tearing test — plan for the next brick (concluded)

Written 2026-09-15. **Concluded 2026-09-16 — see `pod-display-rendering.md`'s
"Frame cadence" and "Widget/component design" sections for the actual
outcome**, which superseded most of this plan's specific technical
predictions (M3a's real-TE-sync branch turned out to be moot; M3b's
buffer-size lever didn't help; the brick itself and its findings were
folded back and the throwaway code removed, 2026-09-16 cleanup). Kept here
as-is for the **methodology** — the milestone-by-milestone, check-in-with-
real-hardware-at-each-step approach below is still a reasonable pattern for
future hardware-in-the-loop debugging, even though the milestones' own
technical content is no longer current. Read `pod-display-rendering.md`
first for what's actually true; read below for how the investigation was
structured.

## Why this brick is different from P0 and `pod-display-lvgl`

Explicit framing from the user, worth restating so the next session doesn't
default to the previous pattern: P0 and `pod-display-lvgl` were both
near-verbatim ports of vendor demos that were already known to work —
useful for isolating whether *this physical board* behaves like the vendor's
reference, but they don't demonstrate the ability to write new,
Auris-original firmware logic. This brick has to. Vendor material (BSP
drivers, LVGL library, the `lv_port_disp.c`/`lv_port_indev.c` porting glue)
is still fair game to reuse as **infrastructure** — re-deriving a working
QSPI/DMA driver from scratch would be pointless risk for no learning value
— but the actual thing under test (the on-screen scene, and whatever
anti-tearing mechanism gets tried) must be original code written for this
brick, not copied from an existing vendor example.

## Recap: what's already confirmed (don't re-derive)

- `tools/debug/pod-display-lvgl/README.md` ("Result: tearing confirmed on
  real hardware") — dragging `lv_demo_widgets()`'s slider **horizontally**,
  at only moderate speed, produces clear, unambiguous tearing. This is a
  real, reproduced hardware defect, not a theoretical concern.
- `docs/clipboard/pod-display-rendering.md` ("Frame cadence") — the CO5300
  panel is told to emit a TE (Tearing-Effect) sync pulse at init
  (`bsp_cd5300.c`, DCS register `0x35`/TEON), but nothing in the vendor BSP
  ever reads it. `flush_dma_done_cb` (`bsp_cd5300.c`) fires purely off the
  DMA-complete IRQ, with zero regard for the panel's own scan-out position.
- `bsp_co5300.h`'s pin table has an unexplained gap at **GPIO 18** (defined
  pins run 10–16, then jump to 19) — the leading candidate for a physically
  routed but software-unused TE line. **Never confirmed on real hardware —
  this is the first thing this brick needs to establish, not an assumption
  to build on.**

## Hard constraint: no SWD, no scope/logic analyzer, no UART wired

Per `project_auris_dev_environment` memory: the user has no SWD debug probe
and doesn't intend to get one now. There is no oscilloscope or logic
analyzer confirmed available either. The only channels available for
debugging this brick are:

1. **USB CDC `printf`** (`pico_stdio_usb`) — same pattern already used in
   both prior bricks, read via a serial terminal on the host PC. **Not yet
   confirmed what terminal program the user has available** — flag this as
   the first practical question to ask them (PuTTY / Tera Term / Python's
   `python -m serial.tools.miniterm <port> 115200`, which needs only
   `pyserial`, likely not yet installed either — check before assuming).
2. **On-screen instrumentation** — a label/counter drawn by the firmware
   itself, readable directly off the panel, no host tooling needed. Coarser
   than serial output but zero setup cost, and the only channel that keeps
   working if USB enumeration itself is part of what's misbehaving.
3. **The user's own eyes**, describing what they see on the physical panel
   in chat. This is the *primary* feedback loop this whole brick runs on —
   design the test scene and the ask-the-user questions around getting
   precise, comparable reports out of that channel, not vague ones.

**Because the RP2350 itself is the only instrument available**, "probing
GPIO 18" in this brick means: configure it as a GPIO input with an edge IRQ
*on the RP2350's own firmware*, count/timestamp edges, and report that count
over one of the two channels above — not an external scope capture.

## Milestones (build and check in with the user after each one — don't build all of this before the first flash)

### M0 — Scaffold, infra only

Reuse the exact recipe from `pod-display-lvgl/README.md` ("What was left
out of the vendored LVGL copy") to bring in `bsp/`, a trimmed `lvgl/`, and
`lv_port/` — this part is legitimately copy-the-recipe, not
reinvent-the-wheel. Cite that README rather than re-deriving the trim list
from scratch. The application code (main `.c` file, the test scene) is
where original work starts.

### M1 — A deterministic, reproducible tear-provoking scene (no mitigation yet)

Goal: replace "the user drags a finger as fast as they can" (inherently
variable, hard to describe precisely) with a **scripted, repeatable**
on-screen motion that's already known to provoke tearing at the same
geometry that triggered it during manual testing — a full-width,
horizontal-moving element. Concretely: an `lv_anim` sweeping some simple
widget (a bar, a filled rectangle, an `lv_arc` segment — genuinely doesn't
matter which per the user's own "even if it's a meaningless GUI combo"
framing) back and forth across the screen at a fixed, chosen speed, driven
by LVGL's own animation timer rather than touch input. Add a plain
on-screen frame/cycle counter label so the user can reference *when* in a
repeating cycle they saw something ("tore near the middle of the sweep,
roughly every other pass" is a usable report; "sometimes" is not).

**Check-in point**: flash this, ask the user to watch a fixed duration (e.g.
30 seconds) and describe what they see — confirm the custom scene
reproduces visible tearing on its own, without needing manual dragging,
before adding any mitigation on top. If it *doesn't* reproduce tearing at
the chosen sweep speed, that's useful information too (implies a speed/
frequency threshold worth narrowing down) — don't skip this checkpoint by
assuming M1 works untested.

### M2 — GPIO 18 probe, layered onto the same firmware

Configure GPIO 18 as input (confirm pull configuration — floating vs.
pulled — against what's electrically expected for an unused-by-software but
physically-driven output pin; needs a judgment call, flag it) with an edge
IRQ (try both edges if unsure which one matters). In the ISR, increment a
counter and record a timestamp (`time_us_64()` or similar). Periodically
(once a second is plenty — don't spam either output channel) report: edge
count since last report, and instantaneous inter-edge period. Report this
over **both** channels 1 and 2 above so the next session isn't blocked on
figuring out the user's serial-terminal situation before getting any signal
at all.

**The actual diagnostic question**: does GPIO 18 show a **periodic edge
independent of drawing activity** — i.e., does it keep ticking at a roughly
constant rate even while the M1 sweep animation is paused/idle, at a rate
plausibly tied to the panel's own internal refresh (a real TE line), or does
it show nothing, noise, or a rate that only correlates with `flush_dma`
calls (evidence it's not a real independent TE signal, or is wired/pulled
wrong)?

**Check-in point — decision gate, needs the user's report before continuing**:

- **If GPIO 18 shows a clean, activity-independent periodic signal** → this
  is real evidence it's the TE line. Proceed to M3a.
- **If it shows nothing, noise, or something that only moves in lockstep
  with `flush_dma` calls** → GPIO 18 probably isn't a usable TE signal (or
  needs a different pull/edge configuration worth trying once before giving
  up on it). If a second attempt doesn't change the picture, proceed to M3b
  instead — this is still a legitimate, useful outcome for this brick, not
  a dead end.

### M3a — Real TE-gated flush (if M2 confirms a usable signal)

Implement the mechanism already sketched in `pod-display-rendering.md`
("Mitigation worth pursuing"): a GPIO-edge IRQ sets a flag (or rings a
doorbell, though this brick is still single-core per the brainstorm's
"LVGL before multicore" ordering, so a flag is enough here), and the flush
path only issues its DMA write right after the next TE edge rather than
immediately on render completion. Concretely this means touching
`disp_flush()` in `lv_port/lv_port_disp.c` (or the `flush_dma` call site in
`bsp/bsp_cd5300.c`) — a deliberate, deviation from the "don't edit vendor
files" note in the prior two bricks' READMEs, and an expected one here,
since modifying the flush-gating logic *is* the anti-tearing strategy being
tested, not an unrelated tweak.

**Real risk worth designing around from the start, not discovering the hard
way**: if GPIO 18 ever stops toggling (wrong pin, wrong pull, a state the
panel doesn't emit TE in, etc.), a flush that waits unconditionally for the
next edge can hang forever — freezing the whole render loop with no
feedback. Build in a bounded timeout (a hardware alarm/timer as a fallback
wake) from the first version of this, not as an afterthought, and keep some
TE-independent liveness indicator on screen (e.g., the M1 cycle counter,
left running via the plain periodic LVGL tick rather than gated on TE) so
the user can distinguish "the mitigation logic hung the board" from "the
mitigation just isn't working."

**Check-in point**: re-run the exact M1 scene (same speed, same widget) and
ask the user to compare directly against their M1 report — does the same
motion at the same speed still tear? Also ask about anything new: visible
judder, a frame-rate drop, or a hang.

### M3b — Fallback interim mitigations (if M2 doesn't confirm a usable TE signal)

Per `pod-display-rendering.md`'s own already-listed interim mitigations:
shrink the buffer band height (LVGL v9 docs suggest ≥1/10 screen as a
floor; the vendor's 1/8 default has room to go smaller) and/or coalesce the
animation's own invalidation rate (don't invalidate faster than some chosen
minimum interval). Re-run the same M1 scene and compare — smaller/less
frequent writes should reduce the probability and visible extent of a tear
even with zero real synchronization, per that file's reasoning, but this
brick is what actually tests whether that holds up against a reproducible
stress case rather than taking it on faith.

### M4 — Write up the result

Whichever path was taken, record the actual observed outcome (not a
prediction) in this brick's own `README.md`, and fold the headline finding
back into `pod-display-rendering.md`'s TE section the same way brick 2's
confirmed-tearing result was folded back in — that section should reflect
the current state of knowledge, not require a reader to chase it through
brick READMEs.

## Open questions to flag rather than silently decide

- GPIO 18's correct pull configuration and which edge (rising/falling/both)
  actually matters — no datasheet confirmation yet (same PDF-tooling gap
  noted in `pod-display-rendering.md`), likely needs trying more than one
  configuration on hardware.
- Whether a blocking wait-for-TE-edge inside `disp_flush()` (simplest to
  implement first) is an acceptable design even for a throwaway brick, given
  it stalls the entire single-core LVGL loop until the next edge — or
  whether it's worth the extra complexity of restructuring around a
  non-blocking pending-flush flag serviced from the main loop instead. Lean
  toward starting with the simple blocking version (matches this whole
  test's spirit of isolating one variable) and only complicating it if the
  timeout/hang risk above turns out to bite in practice.
- What serial terminal software the user actually has available — ask
  early, don't assume.
- Whether 30 seconds of a fixed-speed sweep is a long enough/short enough
  observation window — adjust based on the M1 check-in.
