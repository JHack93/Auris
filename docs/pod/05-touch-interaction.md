# 5. Touch-Driven Interaction

Brainstormed 2026-09-15; **built and hardware-confirmed 2026-09-20**, which turned most of this section from design into record and settled three of [§8](08-open-product-decisions.md)'s open items. The defects that session found are §5.4.

## 5.1 Hardware facts

- Controller: FT6146, I2C address `0x38`, on I2C1 (GPIO 6/7) at 100 kHz standard mode, the vendor's rate. In trigger mode it pulses INT for every new report while a finger is down: **~70 reports a second, measured 2026-10-11** (one read every ~14.6 ms during drags), within the FT6x06 family's "up to 100 Hz".
- **Why the bus stays at 100 kHz (settled 2026-10-11).** Every part on it is rated for 400 kHz: QMI8658 and PCF85063A by their datasheets, the FT6146 by its family's (FT6x06: 10–400 kHz; no FT6146 datasheet exists). The board is what limits it: one 10 kΩ pull-up pair (R7/R8) serves the whole bus — touch through the panel's flex, IMU, RTC and two headers — and fast mode's 300 ns rise time holds with 10 kΩ only up to ~35 pF, below this bus's likely 40–60 pF. 400 kHz would probably work (the RP2350's controller stretches its clock to slow edges rather than corrupting bits) but out of spec, and since the read became asynchronous (below) it would only shorten a touch's latency by ~1 ms, not save frame time. Measured at 100 kHz: **1.37 ms per report read** against 1.28 ms of bus time, **no failed reads**. A soak test with a read-time and failed-read counter on the developer tools ([§4.9](04-display-rendering.md)) is how a faster rate would be qualified, if it ever mattered.
- **No usable sensitivity control (found 2026-10-12).** `0x80` (`ID_G_THGROUP`, the FT6x06 family's detection threshold) reads 10 from the factory and keeps whatever is written, but changes nothing: swept from 2 to 240 on the panel, a very gentle tap and a tap through two layers of jersey registered the same at every value. The part evidently takes its detection tuning from its own firmware. The vendor BSP configures no register beyond reading the chip ID, and no FT6146 datasheet exists. The other registers of that family (`0x81`–`0x85`) were not tried. Software can only filter what the controller already reports (each report carries a weight and an area byte, unverified on this part), so it could make touch less sensitive, never more ([§9](09-runtime-tunables.md) for what that decided).
- **Single-touch only** — `FT6146_LCD_TOUCH_MAX_POINTS = 1` in the vendor BSP, even though the generic touch-data struct has room for 5. No pinch/rotate/multi-finger gestures are physically possible; gesture design is built entirely from single-touch primitives (tap, long-press, drag, swipe-by-velocity).
- IRQ pin GPIO 20, edge-fall, pulled up. **The read is interrupt-driven and asynchronous (since 2026-10-11)**: the INT edge queues the whole report read into the I2C controller's FIFO (the register byte plus 11 read commands, 12 of its 16 entries) and returns; the controller runs the transfer alone, and its RX_FULL interrupt (threshold 11 bytes) parses the report into a sample stamped with the INT time, in a 32-deep queue inside `src/touch/ft6146.c`. No core waits on the bus; an INT arriving mid-transfer is read straight after it. LVGL's read callback takes from that queue on its own timer, so the *function call* is periodic but no bus traffic is — the *bus* is never polled, and an untouched Pod costs nothing.
- **What that replaced, and why.** The read used to block Core 1 for the whole 1.37 ms transfer, sampled once per flushed band during rendering so long frames kept their samples ([§4.11](04-display-rendering.md)). Measured 2026-10-11 with the developer tools' frame cards: **9.3% of every frame drawn with a finger down** (5.75 ms of a 61.4 ms average while dragging the dev-tools list, ~4.2 reads a frame) went on waiting for the bus. The asynchronous read gives that back and takes every report at the moment the controller raises it, rather than at the next band boundary. Moving touch to Core 0 instead was weighed and rejected the same day: only the driver could move (LVGL's input read, hit tests and gesture logic must stay with LVGL, §3.2), it would need a third cross-core queue whose overflow policy the SPSC ring cannot provide ([§3.3](03-multicore.md)), and a blocking read in Core 0's loop would put 1.4 ms of I2C into the USB path — while an asynchronous read removes the cost on Core 1 without any of that.
- **Two guards, both only while something is in progress**, run from LVGL's read callback: a contact with no report for `contact_confirm_ms` is read directly (a missed release edge would otherwise strand a bracket, [§2.7](02-usb-transport.md)), and a transfer still on the bus after ten times its length (14 ms) is aborted and counted as failed — the job the watchdog used to do when a stuck bus hung Core 1 inside the blocking read. A failed read reads as "no contact". **The driver owns I2C1 outright**: a transfer may be in flight at any moment, so nothing else may use the bus (the IMU and RTC are out of scope).

  **Accepted as compliant with [root §4.1](../../CLAUDE.md), decided 2026-09-20** ([§8](08-open-product-decisions.md)'s open item closed). [§4.1](04-display-rendering.md) is about not re-querying *state* on a timer, and nothing here does. The alternative — a fully IRQ-driven `lv_indev_read()` — turned out to be worse than "more plumbing for marginal benefit": it would deliver exactly one read per interrupt, which is precisely the pattern that loses a fast tap (§5.4), and it could not host the lift-up recovery that fixes it.

- **Read during rendering**: the samples queue up while a frame draws and LVGL takes them in order afterwards, each with its own time, which is what the settings panel's slide speed is computed from ([§4.11](04-display-rendering.md)); the intent-ring side is in [§3.5](03-multicore.md).
- **Both interrupts run on Core 1**, because `gpio_set_irq_enabled_with_callback` and `irq_set_exclusive_handler` register on whichever core calls them and `ft6146_init` is reached from `core1_main_entry`. That is load-bearing rather than incidental: the queue's producer then shares a core with its consumer, which takes a sample with interrupts masked — so dropping the oldest on overflow is safe here, unlike in the cross-core rings — and nothing about touch crosses the cores. During a flash write Core 1 is parked with interrupts off; the INT edge is latched and a transfer in flight completes in hardware, both handled when it resumes.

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

**Tap versus drag is decided by distance, not by `LV_EVENT_CLICKED`.** The requirement: a touch that starts on the (large) mute area but slides down is a gesture for the settings panel, not a mute toggle. LVGL's `CLICKED` fires whenever the release lands on the same object, which a downward slide inside a 376 px button does — so it is unusable here. `PRESSED` records the origin, `PRESSING` cancels the tap once travel exceeds `move_cancel_px`, `RELEASED` toggles only if uncancelled. That threshold is also the hook the swipe-down attaches to ([§4.11](04-display-rendering.md)).

**Hold is detected and deliberately does not cancel the toggle.** LVGL's long-press threshold is 400 ms, which a deliberate press easily exceeds; treating a hold as "not a tap" would make the button fail for anyone pressing carefully. With the touch lock on, a hold is what the toggle *requires* (§5.5).

**The mute toggle is one bracket around one value** — `ChangeStart`, `MuteDelta`, `ChangeEnd` emitted together on release, since a toggle is a discrete change rather than a drag ([service §16.3](../service/16-pod-protocol.md)).

**The arc jumps to the finger on press.** A demo arc was observed moving one step per press instead of following the finger, and the cause is in `lv_arc.c:526-541`: the value is slew-rate limited to `chg_rate × elapsed / 1000`, and `last_tick` is set *at the moment dragging begins*, so the first `PRESSING` is permitted a movement of about zero and the knob then creeps at 720°/s. `arc_jump_to_point` sets the value from the touch angle on `PRESSED`, so the widget's own `last_angle` is already the finger's and the limiter has no gap to close; `arc_change_rate` is additionally raised so fast drags are not smoothed into lag.

**Swipe** is assigned as of 2026-09-25: a downward drag from the mute area or from a fault view opens the settings panel, and a sideways drag closes a settings page ([§4.11](04-display-rendering.md)). **Long-press** has one use, on the settings panel's touch lock button, where it opens the lock's page ([§4.11](04-display-rendering.md)); the main screen has none.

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

A second layer covers what the rate cannot: the FT6x06 register family puts an event flag in the top two bits of the X-high byte, and after a contact ends the registers still describe the lift-up and where it happened. A report showing no contact whose flag says *lift-up*, for a contact never reported, is now rebuilt as one press followed by a release. **Speculative by design** — this part may not populate those bits like its FT6206 relatives, in which case the condition never holds and nothing changes — and `ft6146_stats_t.recovered` — *Recovered taps* on the developer tools ([§4.9](04-display-rendering.md)) — says which, rather than leaving it a belief. **First reading, 2026-10-11** (0.8.0 Dev-Release, quick taps on an idle page): 0 recovered, worst interrupt latency 18 ms. Not yet an answer: at that latency a tap may simply never have been short enough to be lost. With the asynchronous read (§5.1) a report is fetched within microseconds of its interrupt, so a tap can now only go unseen if its press raised no interrupt at all (defect 5 below). **Since then *Recovered taps* has read 0 in every session**, busy frames included (user, 2026-10-12): no tap is lost before the read, so the layer stays as a harmless backstop and whether the part sets the flag no longer matters. One guard came with it: a lift-up at exactly the point of the previous release is the same lift read twice (an interrupt arriving mid-transfer triggers a second read of unchanged registers), and is never rebuilt — rebuilt, it would be a mute toggle nobody made.

**2. The arc drew a state nobody chose.** Before any touch it showed a filled right-hand half. `lv_arc_constructor` sets `value = VALUE_UNSET` with indicator angles of 135/270 left from LVGL's default look, and `value_update()` returns early while the value is unset — so an arc that is never explicitly set draws those defaults, which under a 135° rotation is exactly that half. Nothing set it, because `apply_state` only assigned the value `if (pct != s_volume_pct)` and both began at 0. **A widget must be initialised explicitly, not by the first change that happens to differ** — the same trap the view flag had been guarded against and this had not.

**3. The slider flicked back for one frame on release.** Precisely the failure [§2.8](02-usb-transport.md) was written to prevent, reintroduced by ignoring the field that exists to prevent it. `ipc/events.h` states the contract plainly — Core 1 "adopts volume/muted only when this number moves" — and `apply_state` was adopting `snapshot->volume` every tick, so the first tick after release overwrote the user's provisional value with the still-old confirmed one until the resync jumped it forward again. **The snapshot always carries a volume; only `confirm_seq` distinguishes "something to read" from "something new to believe."**

One detail that makes the fix correct rather than merely better: a confirmation arriving while a finger is down returns *without* consuming `confirm_seq`, so it is still owed and is taken on the first tick after release. Marking it adopted there would have discarded it silently — the opposite failure, and a quieter one.

**4. `lv_indev_t` has no `read_timer`** — it lives on `lv_indev_drv_t`. Caught by the compiler, noted only because the period is now set from a tunable rather than from `LV_INDEV_DEF_READ_PERIOD` alone.

**5. The first tap after a long idle was lost (found 2026-09-29/30, firmware 0.5.0).** Reported 2026-09-22: after a long idle the first tap did nothing and the second worked. An ISR-level record of INT edges showed **no edge at all** for the lost tap, so the read path was not at fault: the controller never reported it. Writing G_CTRL = 0 at boot does not keep this part out of its slow "monitor" scan after a longer idle, and a quick tap there raises no interrupt. `ft6146_init` now also writes `0x89 = 0x08` (monitor scan period as fast as active) and `0x87 = 0xFF` (monitor mode entered as late as possible), once at boot, best effort like G_CTRL. No polling and no bus traffic while idle. Confirmed by a day of taps after 30+ minute idles with the same writes applied by hand; one very quick, light tap still missed and is treated as an outlier. The diagnostics that found it (a Touch page in the settings panel, the edge record) stay on the unmerged branch `debug/pod-first-tap-lost` (investigation notes in that branch's `docs/clipboard/pod-first-tap-lost.md`).

## 5.5 Touch lock

Built 2026-12-05 (user's specification throughout). Hands moving around a keyboard brush the panel's edge, and a moving headphone cable is capacitive enough to register; either could change the volume or toggle the mute. The touch lock makes both controls ask for a deliberate press. It is not a screen lock: the settings pull and the fault views work as always.

**Settings** (`pod_settings`, persisted, Pod-only — neither Service nor Nexus knows them):
- one hold time per control, **independent** — the volume arc's and the mute's — each Off, 200, 400, 600, 1000 or 1500 ms (`POD_TOUCH_HOLD_STEPS_MS`); Off means that control is not locked;
- an on/off flag. Off keeps the two times, so turning it back on restores them;
- **both at Off turns the lock off**, and **turning it on with both at Off sets both to 600 ms**.

They are set on the settings panel's touch lock page ([§4.11](04-display-rendering.md)) and stored in layout 2 of the settings record ([§9.5](09-runtime-tunables.md)).

**"Held still"** means the finger stays within `move_cancel_px` of where it landed — the tap-versus-drag threshold the mute already uses, so no new calibration value.

**The volume arc** (`arc_hold_*` in `main_screen.c`):
- The press lands; nothing moves and nothing is sent. A press in the dead gap or on a Pod that is not controllable is refused as an unlocked one is, judged where the finger landed.
- Moving before the hold time drops the whole gesture.
- At the hold time the whole arc thickens by 6 px, 3 outward and 3 inward (user, 2026-12-05): outward it has the 7 px between its edge and the rim, so 4 stay clear and anti-aliasing never touches the rim. An lv_arc grows inward from its box, so the box grows with it, centred. The thickening is an animation started at the press with the hold time as its delay, and its start is what arms the slider: the cue and the permission are one event, with no timer of our own. Redrawing the whole ring is what [§4.3](04-display-rendering.md) warns about; chosen knowingly, since the arc has no knob and anything smaller would be under the finger.
- The first movement past the threshold after that jumps the volume to the finger and opens the bracket, exactly as an unlocked press does on landing; from there the arc follows. Released without moving, nothing is sent. Moving into the dead gap leaves it armed for the next movement.
- LVGL's arc tracks the finger by itself throughout, so while a locked press has no bracket the value is put back in `LV_EVENT_VALUE_CHANGED`, before the frame is drawn. That also resets the widget's last angle, so the drag it later allows starts clean; the jump then sets the finger's angle, which leaves the slew-rate limiter (§5.2) nothing to close.
- On release the arc animates back to its width.

**The mute** (`mute_hold_*`):
- The press lands; a 4 px ring at 240 px diameter, just outside the solid disc, fills clockwise from the bottom over the hold time.
- Its animation's end arms the toggle and plays the press's inward half, which a locked press held back. From there it is an unlocked toggle: release toggles, with the usual outward half.
- Released before the hold time, the ring goes and nothing happens.
- Moving past the threshold — armed or not — gives the press to the settings pull, as an unlocked press does.

**The icon.** While the lock is on, a lock glyph sits beside the link indicator at the rim, and the two are centred as a pair. Only on the controls: the fault views have their big central icon and no room for it.

**The GESTURE page** ([§4.9](04-display-rendering.md)) counts a locked arc press that moved early (*Lock, moved early*) and a locked mute press let go early (*Lock, let go early*), so a lost gesture with the lock on can be told from one the lock refused.
