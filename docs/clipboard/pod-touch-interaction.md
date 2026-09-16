# Pod touch-driven interaction — brainstorm

Independent brainstorm (2026-09-15), not a decision. IMU (QMI8658) and RTC
(PCF85063) are explicitly **out of scope** for this round (user call,
2026-09-15) — everything below is touch-only, even though the vendor board
also exposes those peripherals. Companion to `pod-multicore-interop.md`
(touch lives entirely on Core 1, with LVGL) and `pod-display-rendering.md`
(widget design).

## Hardware ground truth (`auris-demo-materials`,
`WaveShare Resources/RP2350-Touch-AMOLED-1.43-Demo-V2.0/C/`)

- Controller: FT6146, I2C address `0x38`, shared I2C bus at 100 kHz
  (`libraries/bsp/bsp_ft6146.c`/`.h`, `bsp_i2c.c`).
- **Single-touch only**: `FT6146_LCD_TOUCH_MAX_POINTS` is defined as `1` in
  the BSP, even though the generic `bsp_touch_data_t` struct has room for
  up to 5 points. No pinch/rotate/multi-finger gestures are possible on
  this hardware+driver combination — gesture design has to be built entirely
  from single-touch primitives (tap, long-press, drag, swipe-by-velocity).
- IRQ pin: `BSP_FT6146_INT_PIN` = GPIO 20, configured edge-fall, pulled up
  (`gpio_set_irq_enabled_with_callback(BSP_FT6146_INT_PIN,
  GPIO_IRQ_EDGE_FALL, true, gpio_irq_callbac)`). The pull-up matters given
  RP2350's launch-stepping erratum E9 (GPIO pads not reaching true
  high-impedance, affecting floating inputs) — this pin isn't floating, so
  it's likely unaffected, but worth a note if the A2 vs A4 silicon stepping
  on the actual board ever needs checking for other, currently-unused
  floating GPIOs.
- **Real SDK constraint, confirmed while building `tools/debug/pod-display-antitear/`
  (2026-09-16, now removed — see `pod-display-rendering.md`'s "Frame cadence" for the
  outcome): `gpio_set_irq_enabled_with_callback()` installs ONE shared callback for
  ALL GPIO IRQs on the chip, not one per pin.** Calling it a second time (e.g. to add a
  GPIO IRQ for anything else — a future TE line, another sensor) silently replaces the
  first registration; whichever call happened last is the only one whose callback
  actually runs, and it receives every pin's events (dispatch by checking the `gpio`
  parameter is the caller's job, not the SDK's). Any future firmware work adding a
  second GPIO-IRQ source alongside touch must dispatch through one shared handler
  function that checks `gpio` and routes to touch's logic or the new source — not call
  `gpio_set_irq_enabled_with_callback()` again and assume it composes.
- **The read path is already IRQ-gated, not raw-polled**: `bsp_ft6146_read()`
  checks a flag set by the GPIO ISR and returns immediately with
  `points = 0` (no I2C traffic at all) if the flag isn't set. The I2C
  register read only happens when the IRQ actually fired. That said, LVGL's
  input-device model still calls `read_cb` on its own periodic timer
  (default ~30 ms in v8) regardless of whether anything happened — so the
  *bus* isn't polled, but the *function call* still is, on a timer. Two
  ways to read that against the ecosystem's §4.1 no-polling rule:
  - Treat it as compliant in spirit: the expensive/real operation (I2C
    transaction) only happens on genuine IRQ, the cheap flag check is
    negligible. This is what the vendor code already does.
  - Go further: drive `lv_indev_read()` directly from the GPIO IRQ instead
    of LVGL's timer, so there's no periodic call at all, only IRQ-driven
    reads. More faithful to §4.1 literally, more custom plumbing, marginal
    real benefit here since the flag-check cost is already near zero.
  Leaning toward accepting the vendor's flag-gated-timer pattern rather than
  replacing it — the "no polling" principle in the ecosystem doc is really
  about not re-querying *state* (audio state, connection state) on a timer,
  and a near-free periodic function call that immediately no-ops absent an
  IRQ isn't the same category of problem. Worth confirming this reading
  with the user rather than assuming it, since it's a judgment call on
  intent, not a hardware fact.

## Interaction model for the mute + volume UI

Given single-touch and the existing widget plan in `pod-display-rendering.md`
(central mute toggle, surrounding `lv_arc` volume slider):

- **Tap on mute icon** → mute toggle. Straightforward `LV_EVENT_CLICKED` →
  `ChangeStart` immediately followed by `ChangeEnd` (a toggle is a single
  discrete change, not a bracketed drag) — matches the already-decided
  "`ChangeStart`/`ChangeEnd` brackets any Pod-originated change, drag or
  discrete tap alike" (src/Auris.Service/CLAUDE.md §16.3, referenced from
  `docs/clipboard/protocol-design.md`). Nothing new to design here, just
  confirming the tap case maps onto the already-decided bracket model
  cleanly.
- **Drag on the arc** → volume change. `LV_EVENT_PRESSED` on the arc →
  `ChangeStart`; `LV_EVENT_VALUE_CHANGED` fires repeatedly during the drag
  → delta events (rate-limit these before they hit the USB Interrupt OUT
  path — dragging a finger can generate far more LVGL value-changed events
  per second than are useful or than the fixed 64-byte Interrupt frame
  cadence should carry; needs a debounce/coalesce step, not raw pass-
  through); `LV_EVENT_RELEASED` → `ChangeEnd`.
- **Long-press** (mute icon or arc) is free real estate on single-touch
  hardware — LVGL's indev already tracks press duration
  (`LV_EVENT_LONG_PRESSED`) without needing multi-touch. No concrete use
  identified yet (nothing in the ecosystem doc calls for one), flagging as
  an available gesture slot rather than assigning it a function
  speculatively.
- **Swipe** (fast drag with net displacement below what a "deliberate arc
  drag" would produce) is the other free primitive — same caveat, no
  assigned use yet. Worth discussing whether e.g. a swipe should do
  something distinct from a slow arc drag (profile switch? next paired
  device, if multi-Pod-per-device association is ever a per-Pod UI concern
  rather than purely a Service-side mapping per §4.5?) rather than
  inventing an answer here.

## Debounce/coalescing detail worth flagging now

Because LVGL will happily emit a `LV_EVENT_VALUE_CHANGED` on essentially
every rendered frame during a drag, and the control channel sends
fixed-size 64-byte Interrupt frames (§5.3), naively forwarding every LVGL
delta to Core 0 (and from there to a USB frame) risks flooding both the
cross-core ring buffer and the USB Interrupt endpoint well beyond what's
perceptible or useful. Coalescing (send the latest value at some capped
rate, e.g. tied to the render tick rather than every LVGL internal event)
belongs on Core 1, before the semantic event ever reaches the Core 0 ring
buffer described in `pod-multicore-interop.md` — keeps Core 0's protocol
logic simple (it just forwards whatever `ChangeStart`/delta/`ChangeEnd`
events arrive, at whatever rate Core 1 decided was sensible) rather than
needing its own rate-limiting logic duplicating Core 1's.

## Open questions to discuss

- Whether long-press / swipe get assigned a function at all in v1, or stay
  reserved.
- Exact delta coalescing rate (tied to LVGL tick? a fixed ms interval
  independent of render rate?) — needs a number, currently just "needs
  one."
- Whether to accept the vendor's IRQ-flag-gated-but-still-timer-invoked
  `read_cb` pattern as satisfying §4.1, or push further to a fully
  IRQ-driven `lv_indev_read()` call with no periodic timer at all.
