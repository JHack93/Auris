# 5. Touch-Driven Interaction

Brainstormed 2026-09-15; **built and hardware-confirmed 2026-09-20**, which turned most of this section from design into record and settled three of [§8](08-open-product-decisions.md)'s open items. The defects that session found are §5.4.

## 5.1 Hardware facts

- Controller: FT6146, I2C address `0x38`, shared 100 kHz I2C bus.
- **Single-touch only** — `FT6146_LCD_TOUCH_MAX_POINTS = 1` in the vendor BSP, even though the generic touch-data struct has room for 5. No pinch/rotate/multi-finger gestures are physically possible; gesture design is built entirely from single-touch primitives (tap, long-press, drag, swipe-by-velocity).
- IRQ pin GPIO 20, edge-fall, pulled up. The read path is IRQ-gated, not raw-polled: `src/touch/ft6146.c` checks a flag set by the GPIO ISR and drives zero I2C traffic if it isn't set — the *bus* is never polled, so an untouched Pod costs nothing. LVGL calls the read callback on its own timer regardless, so the *function call* is periodic even though the expensive operation is not.

  **Accepted as compliant with [root §4.1](../../CLAUDE.md), decided 2026-09-20** ([§8](08-open-product-decisions.md)'s open item closed). [§4.1](04-display-rendering.md) is about not re-querying *state* on a timer, and nothing here does. The alternative — a fully IRQ-driven `lv_indev_read()` — turned out to be worse than "more plumbing for marginal benefit": it would deliver exactly one read per interrupt, which is precisely the pattern that loses a fast tap (§5.4), and it could not host the lift-up recovery that fixes it.

- **Also sampled during rendering, since 2026-09-25.** `flush_cb` reads the controller once per band (at most once per read period) into a timestamped queue, which LVGL drains in order. The reason and the consequences are in [§4.11](04-display-rendering.md); the intent-ring side is in [§3.5](03-multicore.md).
- **The ISR runs on Core 1**, because `gpio_set_irq_enabled_with_callback` registers on whichever core calls it and `ft6146_init` is reached from `core1_main_entry`. That is load-bearing rather than incidental: it puts the interrupt on the same core as `lv_indev`'s read, so nothing about touch crosses the cores. [§3.2](03-multicore.md)'s reasoning holds — Core 0 does not want raw `(x, y)`, and moving touch there would put blocking I2C in the USB path.

- **The contact survives a busy core; the read does not.** The controller is an independent chip: it detects the touch and asserts INT whatever either core is doing, and holds the data in its own registers. What can be lost is our *read* of it — see §5.4.
- **Real SDK gotcha, confirmed while building a since-deleted display brick**: see [§4.7](04-display-rendering.md)'s second bullet — `gpio_set_irq_enabled_with_callback()`'s one-shared-callback-for-the-whole-chip behavior applies here directly, since touch is the first (and currently only) consumer of a GPIO IRQ.

## 5.2 Interaction model

Built 2026-09-20 in `src/ui/main_screen.c`. Three user-set requirements drove the shape, and each needed a mechanism rather than a setting.

**The hit areas are circles, and they are complementary.** The user's rule: almost the whole area inside the arc toggles mute, with a safety gap from the slider, even though the visible icon is far smaller. That makes the button's *square* overlap the slider at all four corners, which must not belong to it. Both objects therefore use `LV_OBJ_FLAG_ADV_HITTEST` with an `LV_EVENT_HIT_TEST` handler, against one shared radius and the same centre — the mute area takes `d² <= r²`, the arc takes `d² > r²`. One `<=` and one `>` against one constant means no radius is claimed twice and none is left unclaimed.

| Radius from centre | Owner |
|---|---|
| 0 – 188 | mute toggle |
| 188 – 202 | slider — the user's safety gap, deliberately on the slider's side |
| 202 – 226 | slider — the painted track |
| 226 – 233 | slider — bare rim, reached via an extended click rectangle |

Rejecting a corner does not swallow the touch: `lv_indev_search_obj` returns NULL for a child whose hit test fails and its parent's loop continues to the next sibling. That only works downward, which makes **child order load-bearing** — the mute area is created after the arc so it gets first refusal.

Giving the arc the whole annulus rather than the painted track is why an off-track tap works at all. It also widened a hazard, which is the next bullet.

**A press in the arc's dead gap is refused, not snapped.** The 90° gap at the bottom is where the link indicator sits and where a thumb lands by accident. Snapping anything there to the nearer end means such a tap sets the volume to 0 or to **maximum** — the one mistake on this screen a user would actually mind. Presses within `arc_gap_tolerance_deg` of either end clamp to that end; deeper in they are refused outright.

Refusing needed a second mechanism to stay protocol-legal: LVGL's arc keeps tracking the finger after a press the application declined, so those value changes would leave as deltas with **no `ChangeStart` in front of them**, breaking [§2.7](02-usb-transport.md)'s rule that no delta appears outside a bracket. An explicit `s_arc_bracket` latch gates every delta and the closing `ChangeEnd` on whether a bracket was actually opened — which closes the same hole for the not-controllable case, where a Pod becoming controllable mid-gesture would otherwise start emitting into a bracket nobody opened.

**Tap versus drag is decided by distance, not by `LV_EVENT_CLICKED`.** The requirement: a touch that starts on the (large) mute area but slides down is a gesture for the settings panel, not a mute toggle. LVGL's `CLICKED` fires whenever the release lands on the same object, which a downward slide inside a 376 px button does — so it is unusable here. `PRESSED` records the origin, `PRESSING` cancels the tap once travel exceeds `move_cancel_px`, `RELEASED` toggles only if uncancelled. That threshold is also the hook the swipe-down attaches to when it exists.

**Hold is detected and deliberately does not cancel the toggle.** LVGL's long-press threshold is 400 ms, which a deliberate press easily exceeds; treating a hold as "not a tap" would make the button fail for anyone pressing carefully. Long-press remains unassigned ([§8](08-open-product-decisions.md)); when it gets a function, that is where it takes the release away from the toggle.

**The mute toggle is one bracket around one value** — `ChangeStart`, `MuteDelta`, `ChangeEnd` emitted together on release, since a toggle is a discrete change rather than a drag ([service §16.3](../service/16-pod-protocol.md)).

**The arc jumps to the finger on press.** A demo arc was observed moving one step per press instead of following the finger, and the cause is in `lv_arc.c:526-541`: the value is slew-rate limited to `chg_rate × elapsed / 1000`, and `last_tick` is set *at the moment dragging begins*, so the first `PRESSING` is permitted a movement of about zero and the knob then creeps at 720°/s. `arc_jump_to_point` sets the value from the touch angle on `PRESSED`, so the widget's own `last_angle` is already the finger's and the limiter has no gap to close; `arc_change_rate` is additionally raised so fast drags are not smoothed into lag.

**Swipe** is assigned as of 2026-09-25: a downward drag from the mute area or from a fault view opens the settings panel, and a sideways drag closes a settings page ([§4.11](04-display-rendering.md)). **Long-press** remains unassigned ([§8](08-open-product-decisions.md)).

## 5.3 Delta coalescing — solved by quantisation, not by a rate

**Decided 2026-09-20**, closing [§8](08-open-product-decisions.md)'s "exact coalescing rate" item without choosing a rate.

The problem stands as described: LVGL emits `LV_EVENT_VALUE_CHANGED` on essentially every rendered frame of a drag, and forwarding each one to Core 0 and from there into a 64-byte Interrupt frame would flood the ring and the endpoint far past what anyone can perceive.

The answer is that **the arc works in whole percent, while the wire works in basis points** (0..10000, `AURIS_VOLUME_FULL_SCALE`). A 0..10000 arc changes value on nearly every pixel of travel; a 0..100 arc changes at most 100 times across the whole sweep, and LVGL only fires the event when the value actually changes. So coalescing happens at the source, with no timer, no rate to tune, and no second place where the same decision could drift.

**The cost, stated rather than hidden:** a Service-confirmed 4567 bp displays as 45% and re-sends as 4500 on the next gesture. That only ever happens when the user is already choosing a new value, so it is a rounding of the starting point rather than a silent correction of a value nobody touched. User-confirmed as the wanted behaviour (1% steps).

This keeps §5.3's original architectural point intact — coalescing belongs on Core 1, before the event reaches the ring, so Core 0 forwards whatever arrives at whatever rate Core 1 decided.

## 5.4 What the hardware said, 2026-09-20

Four defects, none of which the build could catch and three of which survived reading the code. Recorded because each is a class of mistake rather than a typo.

**1. A fast tap was invisible, and the cause was the sampling rate, not the thresholds.** Roughly half of quick taps did nothing; slow ones always worked. `s_irq` is a single boolean and the read asks the controller for its *current* state — so a tap whose touch-down and lift-up both fall between two reads collapses into one flag, and the read that follows finds nothing touching. At the stock 30 ms period a 40-100 ms tap could land entirely inside one gap. The symptom looked like a threshold problem and was not: the arc, which has no threshold at all, was missing taps too, which is what pointed upstream of both.

Fixed by sampling: read period 30 → 5 ms, and Core 1's loop 10 → 2 ms, because **LVGL cannot read its input device more often than `lv_timer_handler` runs** — at a 5 ms loop the 5 ms period would land as "sometimes 10", the same beat frequency in a new place.

A second layer covers what the rate cannot: the FT6x06 register family puts an event flag in the top two bits of the X-high byte, and after a contact ends the registers still describe the lift-up and where it happened. A report showing no contact whose flag says *lift-up*, for a contact never reported, is now rebuilt as one press followed by a release. **Speculative by design** — this part may not populate those bits like its FT6206 relatives, in which case the condition never holds and nothing changes — and `ft6146_stats_t.recovered` — *Recovered taps* on the dev-tools page ([§4.9](04-display-rendering.md)) — says which, rather than leaving it a belief. **First reading, 2026-10-11** (0.8.0 Dev-Release, quick taps on an idle page): 0 recovered, worst interrupt latency 18 ms. Not yet an answer: at that latency a tap may simply never have been short enough to be lost.

**2. The arc drew a state nobody chose.** Before any touch it showed a filled right-hand half. `lv_arc_constructor` sets `value = VALUE_UNSET` with indicator angles of 135/270 left from LVGL's default look, and `value_update()` returns early while the value is unset — so an arc that is never explicitly set draws those defaults, which under a 135° rotation is exactly that half. Nothing set it, because `apply_state` only assigned the value `if (pct != s_volume_pct)` and both began at 0. **A widget must be initialised explicitly, not by the first change that happens to differ** — the same trap the view flag had been guarded against and this had not.

**3. The slider flicked back for one frame on release.** Precisely the failure [§2.8](02-usb-transport.md) was written to prevent, reintroduced by ignoring the field that exists to prevent it. `ipc/events.h` states the contract plainly — Core 1 "adopts volume/muted only when this number moves" — and `apply_state` was adopting `snapshot->volume` every tick, so the first tick after release overwrote the user's provisional value with the still-old confirmed one until the resync jumped it forward again. **The snapshot always carries a volume; only `confirm_seq` distinguishes "something to read" from "something new to believe."**

One detail that makes the fix correct rather than merely better: a confirmation arriving while a finger is down returns *without* consuming `confirm_seq`, so it is still owed and is taken on the first tick after release. Marking it adopted there would have discarded it silently — the opposite failure, and a quieter one.

**4. `lv_indev_t` has no `read_timer`** — it lives on `lv_indev_drv_t`. Caught by the compiler, noted only because the period is now set from a tunable rather than from `LV_INDEV_DEF_READ_PERIOD` alone.

**5. The first tap after a long idle was lost (found 2026-09-29/30, firmware 0.5.0).** Reported 2026-09-22: after a long idle the first tap did nothing and the second worked. An ISR-level record of INT edges showed **no edge at all** for the lost tap, so the read path was not at fault: the controller never reported it. Writing G_CTRL = 0 at boot does not keep this part out of its slow "monitor" scan after a longer idle, and a quick tap there raises no interrupt. `ft6146_init` now also writes `0x89 = 0x08` (monitor scan period as fast as active) and `0x87 = 0xFF` (monitor mode entered as late as possible), once at boot, best effort like G_CTRL. No polling and no bus traffic while idle. Confirmed by a day of taps after 30+ minute idles with the same writes applied by hand; one very quick, light tap still missed and is treated as an outlier. The diagnostics that found it (a Touch page in the settings panel, the edge record) stay on the unmerged branch `debug/pod-first-tap-lost` (investigation notes in that branch's `docs/clipboard/pod-first-tap-lost.md`).
