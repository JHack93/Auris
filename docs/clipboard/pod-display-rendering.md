# Pod display rendering strategy — brainstorm

Independent brainstorm (2026-09-15), not a decision. Companion to
`pod-multicore-interop.md` (rendering lives entirely on Core 1 there) and
`pod-execution-optimization.md` (the CPU/flash-side techniques referenced
below). Ecosystem CLAUDE.md §5.1: Pod "shows Service's state... never
assumes its intent has taken effect until Service confirms it" — that
constraint shapes the widget/state design section at the end, not just the
pixel pipeline.

## Hardware ground truth (cited from `auris-demo-materials`,
`WaveShare Resources/RP2350-Touch-AMOLED-1.43-Demo-V2.0/C/`)

- Panel: CO5300 round AMOLED, **466×466**, RGB565 (`LV_COLOR_DEPTH 16` in
  the vendored `libraries/lvgl/lv_conf.h`).
- Bus: not a hardware QSPI peripheral — a **PIO state machine** bit-bangs
  4-bit-wide QSPI (`libraries/bsp/pio_qspi.c`/`.pio`), fed by **DMA**
  (`pio_qspi_dma_init`, `DMA_SIZE_8`, DREQ tied to the PIO TX FIFO), with a
  DMA-IRQ1 callback signaling flush-done (`bsp_dma_channel_irq.c`). The
  flush call itself (`flush_dma` in `libraries/bsp/bsp_cd5300.c`) is
  fire-and-forget: it sets the panel's write window then kicks the DMA and
  returns — LVGL's expected "flush is async, call `lv_disp_flush_ready()`
  from the completion callback" model is already what the vendor BSP does.
  This is a solid foundation to build on, not something to redesign from
  scratch.
- Bus rate: `pio_qspi_init(BSP_OLED_SCLK_PIN, BSP_OLED_D0_PIN,
  75*1000*1000, ...)`. The PIO program (`pio_qspi.pio`) is two instructions
  — `out pins,4 side 0` / `nop side 1` — one nibble out + one sclk edge per
  instruction, so **one byte = one full sclk period**. At a 75 MHz target
  that's a theoretical **~75 MB/s** sustained pixel-data rate once DMA is
  feeding the FIFO continuously. A full 466×466×16bpp frame is 434,312
  bytes → **~5.8 ms** to blast the whole panel, comfortably inside a 16.6 ms
  (60 fps) budget. Caveat: this assumes the DMA never starves the PIO FIFO
  and the CO5300's own internal RAM write path can actually sustain that
  rate — the vendor demo drives it at exactly this rate successfully, so
  it's a reasonable working assumption, but worth confirming against
  `AMOLED Display datasheet.pdf`'s panel-side write timing before leaning on
  the 5.8 ms number for anything latency-critical.
- **This reframes the real bottleneck.** The QSPI bus is not the
  constraint — SRAM budget and CPU-side software rasterization time are.
  That should drive the buffer-size decision below, not "how much can the
  bus carry."
- I2C bus (touch, and whatever else shares it) runs at 100 kHz standard
  mode (`bsp_i2c_init` → `i2c_init(BSP_I2C_NUM, 100*1000)` in
  `libraries/bsp/bsp_i2c.c`) — slow, but touch is the only device on it in
  scope right now, and it's IRQ-gated (see `pod-touch-interaction.md`), not
  polled, so 100 kHz isn't a real constraint for touch alone.

## Framebuffer budget: why full-frame is a non-starter

WaveShare's own raw demo (`examples/amoled/amoled_flush_rgb/amoled_flush_rgb.c`)
allocates one static full-screen buffer: `uint16_t color_arr[466*466]` =
**434 KB** — out of 520 KB total SRAM. That leaves ~86 KB for both cores'
stacks, LVGL's own heap, USB buffers, and all protocol/business-logic state
combined. It's a "does the panel light up" test, not a pattern to copy for
a real product, especially one that's also running TinyUSB and a second
core on the same chip.

WaveShare's own LVGL port (`examples/lvgl/lv_port/lv_port_disp.c`) already
demonstrates the better path and is the one Auris Pod should start from:
**partial-render, double-buffered**. Its actual default
(`enabled_direct_mode = false`) allocates two buffers of
`width*height*2/8` bytes ≈ **54.3 KB each** (≈108.6 KB total) — 1/8 of
screen height per buffer (~58 rows of 466 px RGB565). LVGL draws into one
buffer while DMA flushes the other (`flush_dma` + IRQ-driven
`lv_disp_flush_ready()`), so rendering and bus transfer overlap — matches
the "create TWO buffers" mode LVGL's own porting comments describe.

That 1/8-screen split is a starting point, not gospel — LVGL's own v9 docs
recommend **≥1/10 screen size** for `LV_DISPLAY_RENDER_MODE_PARTIAL`. Given
the bus math above (bus is not the bottleneck), there's room to go smaller
(more, thinner bands = less SRAM held per buffer, more flush calls) or
larger (fewer flush calls, more SRAM committed) — this is a real tuning
knob to measure on hardware once the UI is built, not something to guess at
on paper. A reasonable brainstorm target: keep total buffer budget under
~60–80 KB combined (two buffers), leaving comfortable headroom in the ~86 KB
"everything else" pool the full-frame approach would have consumed
entirely.

### How the band pipeline actually overlaps (worked example)

Follow-up question worth answering with real numbers rather than just
"yes, double buffering happens": this isn't a literal N-stage assembly
line, it's a **2-buffer ping-pong repeated once per band**, and it's worth
seeing why that's equivalent to (and simpler than) an N-stage pipeline.

Take the vendor's own 1/8-screen buffer size (~58 rows, ≈54 KB) as the
worked example — call it 8 bands for a full-screen redraw:

1. LVGL rasterizes band 1 into buffer A (CPU-bound, blocking on this core).
2. `flush_cb` hands buffer A to `flush_dma`, which kicks the DMA transfer
   and **returns immediately** (`libraries/bsp/bsp_cd5300.c`).
3. LVGL is free to start rasterizing band 2 into buffer B *while buffer A
   is still in flight* — this is the actual overlap, and it's why LVGL's
   own porting comment (`lv_port_disp.c`) describes two buffers as making
   "rendering and flushing parallel."
4. When buffer A's DMA completes, the DMA-IRQ1 callback fires
   `lv_disp_flush_ready()`, which frees buffer A to receive band 3 once
   band 2 is filled — and so on, alternating A/B for all 8 bands.

Per-band numbers, using the bus math above: one band is
466 × 58 × 2 ≈ 54,056 bytes → **≈0.72 ms** to transfer at ~75 MB/s. Eight
bands → ≈5.8 ms total transfer time for a full-screen redraw, matching the
whole-frame figure above (good cross-check). The question that actually
determines whether the pipeline is bus-bound or CPU-bound is: does
rasterizing one band take more or less than 0.72 ms? Anti-aliased arc/text
rendering is real per-pixel work, and for content this simple it's
plausible either way without measuring — but if rasterization is the
slower stage (which I'd bet on, given the earlier finding that the bus
isn't the constraint), then the DMA transfer time is **fully hidden**
behind the next band's render, and the effective frame time is just
"however long the CPU takes to rasterize the dirty region," full stop —
the bus contributes nothing to the critical path. That's the real payoff
of the double-buffer pipeline, and it's measurable on hardware (DWT cycle
counter around the render call vs. the flush-done IRQ timestamp) rather
than something to take on faith.

Band count is a knob, not a fixed choice: thinner bands (more of them) —
smaller buffers, more `flush_cb`/DMA-setup/IRQ overhead per frame; thicker
bands (fewer of them) — bigger SRAM commitment, less per-call overhead,
more of each band's render time available to overlap with the *previous*
band's still-in-flight transfer. The vendor's 1/8 split and LVGL v9's own
"≥1/10 screen" recommendation are both reasonable starting points to
measure from, not a number to derive analytically before real UI exists.

### Frame cadence: change-gated sending, and a real V-Sync question

Two follow-up questions worth separating, because they're different claims
about the same pipeline:

**"Only send a frame when something actually changed" — already true, not
a gap.** LVGL's `lv_timer_handler()` checks its invalidated-area list every
time it's called; if nothing is dirty (no running animation, no touch
changed anything), it returns without rasterizing anything or calling
`flush_cb` at all. The periodic tick that drives this
(`add_repeating_timer_ms(1, ...) → lv_tick_inc(1)`, per
`pod-usb-stack.md`'s honesty-check section) is genuinely cheap — it's a
counter increment, not a render — and it's the *only* thing that's
unconditionally periodic. Actual rendering and actual `flush_dma` calls
already only happen when the invalidated-area list is non-empty. So the
"acceptable minimal polling" framing is right, and it turns out to already
be the LVGL default rather than something to add.

**A real Tearing-Effect (TE) / V-Sync signal is a different thing from
what's currently used — and there's concrete evidence the panel supports
one that the reference firmware never wires up.** What the vendor BSP
already uses — the DMA-done IRQ driving `lv_disp_flush_ready()` — tells
the firmware "the QSPI write of this band into the CO5300's GRAM
finished." A genuine TE signal is the panel driver IC telling the host
"I'm at a safe point in my own internal refresh cycle to accept new GRAM
writes without the physical scan-out tearing between old and new data" —
a different completion event entirely, and the real V-Sync analog here.

**Found in `bsp_cd5300.c`'s own init command table** (line 103):
`{.reg = 0x35, .data = {0x00}, .data_bytes = 1, .delay_ms = 0}`. Register
`0x35` is the standard MIPI DCS **"Tearing Effect Line ON" (TEON)**
command — well-known, unambiguous, used across essentially every
MIPI-DCS-compatible display driver IC. The panel is explicitly being
commanded to start emitting a TE sync pulse on its own TE output pin
(parameter `0x00` = V-blanking-only mode, vs. `0x01` for V+H-blanking).
That's hard evidence the CO5300 silicon supports host-side sync and is
actively told to produce it. **But nothing in the BSP ever reads it** — no
GPIO is reserved for a TE input anywhere in `bsp_co5300.h`'s pin table
(only SCLK, D0–D3, CS, RST, PWR — 10–16, 19), no IRQ handler references
one. The reference firmware turns TE on at the panel and then never
listens to it.

This also resolves the "does the chip handle GRAM/scan-out coherency
internally" question this file previously left open: a chip with real
internal auto-double-buffering wouldn't need to expose a TE line for host
synchronization at all. The fact TEON exists and gets enabled is itself
evidence against that — the panel is telling us it *needs* host-side sync
to avoid tearing, and the reference firmware just doesn't provide it. This
is exactly the shape of bug that produces intermittent, content-dependent
tearing with no error anywhere — worth taking seriously as a plausible
explanation for past trouble getting this device to look right, not
filed as low-stakes.

**Update (2026-09-15) — tearing confirmed on real hardware**, in
`tools/debug/pod-display-lvgl/` (the LVGL partial-buffer brick built after
this file was first written). Dragging `lv_demo_widgets()`'s slider
horizontally, at only moderate speed, produced clearly visible tearing —
unambiguous, not a widget-border artifact. This isn't a new finding about
the mechanism (the TEON-enabled-but-never-read gap described above was
already correctly diagnosed from the vendor source before any hardware
existed to test it), but it upgrades the claim from "a plausible
explanation for past trouble" to "a reproduced, hardware-observed defect"
— see that brick's `README.md` ("Result: tearing confirmed on real
hardware") for the full writeup, including a plausible (not yet verified)
explanation for why horizontal drag specifically triggers it more readily
than other interactions (likely higher `flush_dma` call frequency from
repeated full-width, short-height invalidated regions).

**Resolved (2026-09-16), on real hardware — GPIO 18 is not a usable TE
signal.** `tools/debug/pod-display-antitear/` probed it directly: GPIO
18 configured as input, no pull, edge IRQ on both edges, continuously
monitored over many seconds of active rendering (confirmed alive via an
independent flush counter, not just inferred). **Zero edges, ever.**
Not noisy, not intermittent — flatly absent. Per that brick's own
decision gate, this is treated as a clean negative result, not
re-litigated with further pull-config permutations (a real TE output
would be actively driven regardless of pull; the signal's total absence
over a long window doesn't fit "wrong pull," it fits "not physically
connected here"). Confirmed against `AMOLED Display datasheet.pdf`
(pulled via the `auris-rp2350-reference` skill; no `pdftoppm`/`poppler`
on that machine either, worked around with `pypdf` instead of the PDF
tooling this section originally flagged as missing) that the vendor's
own init sequence deliberately configures TE Mode 3 (register `0x44`
STESL, N=471 — a single ~35 µs pulse per frame, positioned just past the
454-line active area, squarely in V-blank) — a sane, intentional setup,
which makes "not wired to this pin on this board" the more likely
reading than "misconfigured." If a future session wants to keep
chasing a real TE line, it's probably on a pin this document hasn't
considered yet, not a pull/edge tweak on GPIO 18.

**Tested on real hardware (2026-09-16, `tools/debug/pod-display-antitear/`)
and found NOT to meaningfully help, for a full-height/full-screen-spanning
animated element** — worth recording precisely, since the earlier
reasoning above ("shrinks both the probability and extent of a tear") was
plausible but untested when written, and turned out to be incomplete:
- **TE-gated flush (real sync)**: implemented, gated on GPIO 18 with a
  bounded timeout so a non-toggling pin degrades to slow rather than
  hanging. Moot given the GPIO 18 result above — every flush timed out,
  adding latency with zero synchronization benefit. Confirmed on hardware
  that tearing was unchanged from the ungated baseline, exactly as the
  mechanism predicts (a wait that always times out can't correlate flush
  timing to scan position).
- **Smaller partial-flush buffers** (vendor's 1/8 screen → 1/16): no
  visible change on hardware. The reasoning wasn't wrong in isolation
  (smaller writes are individually faster), but it doesn't help *this*
  test scene, because of the point below.
- **Delta-coalescing the invalidation rate**, including a follow-up
  attempt using the panel's *datasheet-confirmed* 60 Hz native refresh
  rate (not a guess — "AC characteristics of Tearing Effect Signal
  (Frame Rate = 60Hz)" and "Vertical Frame rate VFR = 60 Hz", both in
  `AMOLED Display datasheet.pdf`) to precisely cadence-match the redraw
  rate to it: **did** produce a qualitative change — tearing went from a
  smeared, homogeneous pattern to "0 or 1 torn row per frame, slowly
  drifting position" (the expected signature of closing a phase-mismatch
  from ~4% down to near-zero, with only the residual, unavoidable drift
  from the panel's own free-running ~22 MHz oscillator against the
  RP2350's clock — no shared reference exists without a real TE line).
  **But this changes the tear's *appearance*, not whether it happens.**
- **Why buffer size and coalescing don't fix the fundamental problem
  here**: the test scene's own geometry defeats the "smaller/less
  frequent writes" theory before either lever gets a chance — a
  full-height (or near-full-height) animated element invalidates most of
  the panel's bands on *every* frame, regardless of how small an
  individual buffer/DMA burst is or how the update rate is tuned. There's
  no quiet moment where only one band is dirty for this kind of content.

**Conclusion (2026-09-16): parameter tuning cannot fix tearing without a
real TE signal, and this hardware doesn't expose one on the pin this
project checked.** The actionable mitigation is at the **content/UI
design level, not the rendering pipeline**: real Auris Pod UI should
avoid full-screen or full-height animated elements that sweep across
most of the panel every frame. A widget whose invalidated region reliably
fits inside a *single* partial-buffer band (e.g. the volume arc's changed
segment, the mute icon toggling) may simply never trigger a visible tear
in the first place, because there's no cross-band motion to catch the
scan-out mid-transit the way this brick's deliberately-tall test bar did.
This is now a **real constraint on the widget/component design section
below**, not just a rendering-pipeline tuning question — see "Widget/
component design".

One concrete hardware constraint already baked into the vendor port:
`example_lvgl_rounder_cb` snaps every flush rectangle to **even x1/y1,
odd x2/y2** (2-pixel alignment). That's not arbitrary LVGL boilerplate —
it's a real requirement of the CO5300 write-window addressing at this bit
width, and any custom rounder/partial-refresh logic Auris Pod writes needs
to preserve it.

**LVGL v8 gotcha, hit and confirmed by reading `lv_anim.c` directly (2026-09-16,
`tools/debug/pod-display-antitear/`, now removed): `lv_anim`'s `ready_cb` and
`start_cb` do NOT fire per-repetition with `LV_ANIM_REPEAT_INFINITE` + playback.**
`anim_ready_handler()` only calls `ready_cb` when the animation is actually deleted
from LVGL's internal list, and an infinite-repeat animation's `repeat_cnt` never
reaches 0, so it's never deleted — `ready_cb` never fires, full stop. `start_cb` has
the mirror problem (`start_cb_called` is a one-shot latch, never reset between legs).
Any future firmware logic that needs to run once per leg/repetition of an infinite,
playback-enabled animation (a counter, a sound cue, a haptic tick) must hook this into
`exec_cb` instead (which does run on every value change, unconditionally) with
whatever edge-detection the use case needs — not `ready_cb`/`start_cb`, which silently
never fire in this combination.

**Round-panel UI-text gotcha, also from the same removed brick: on-screen text/labels
placed away from vertical center get cut off fast.** The general "corners are wasted"
point above is about content placement; this is specifically about how narrow the
*usable width for a line of text* gets near the top/bottom of a 466 px round panel —
at the panel's very top edge the visible chord is only ~130-150 px wide, versus the
full 466 px at vertical center. Any debug overlay, status text, or real-UI label that
isn't near vertical center needs to budget for that chord width, not the panel's full
diameter, or it'll be silently clipped by the physical bezel with no software-visible
error.

## LVGL v8 vs v9

The vendored library is **LVGL v8** (`lv_disp_drv_t`/`lv_area_t` API,
`lv_port_disp.c` style — confirmed by the absence of `lv_display.h`/
`lv_draw_buf_t`, which are v9-only). Worth an explicit decision rather than
defaulting to "use what the vendor shipped":

- **Stay on v8**: proven with this exact BSP, least risk, fastest to a
  working demo, WaveShare's porting layer is a direct starting point.
- **Move to v9**: `lv_draw_buf_t` is a proper abstraction over pixel
  buffers (stride, color format, cache hints) instead of raw pointers;
  `LV_DISPLAY_RENDER_MODE_PARTIAL` is a first-class mode rather than "mode
  1 of 3" in a template comment; v9 also has a real software-renderer
  "draw unit" concept (`LV_DRAW_SW_DRAW_UNIT_CNT`) that's relevant if
  Auris Pod ever wants to split rasterization work across both cores
  (LVGL v9 supports multiple software draw units executing in parallel —
  worth knowing this exists even if Core 0 staying USB-only rules it out
  for v1, per `pod-multicore-interop.md`). Costs: re-porting the CO5300/
  FT6146 glue from the v8-shaped BSP, more surface area to get wrong on
  first bring-up.

Leaning toward v8 for v1 (ship the display bring-up on the proven path,
revisit once the UI shape is stable) but flagging this explicitly rather
than silently picking one.

## Round-display-specific waste

LVGL (v8 or v9) draws to a rectangular buffer/coordinate space regardless
of the physical circular viewport — pixels outside the visible circle still
get rasterized and flushed unless something actively avoids it. For a
466×466 circle, the corners of the bounding square are pure waste: roughly
`1 - π/4 ≈ 21.5%` of the square's area is completely outside the circle.
Options, not mutually exclusive:

- Keep the whole UI's actual content within an inscribed circle/rounded
  layout (which the mute-toggle + arc-volume-slider design naturally does
  anyway — nothing needs to be drawn in the corners in the first place, so
  this may be a non-issue by construction rather than something to solve in
  the rendering pipeline).
  - **This is the one to actually pursue.** For the specific UI in scope —
    a central mute icon plus an arc slider around it — there is no content
    in the square's corners at all if the background is a solid/near-solid
    color. Combined with per-line dirty-rect flushing (below), the corner
    pixels get flushed as part of whatever row band they're in, but never
    re-rasterized unless that band actually changes — so the "waste" is
    mostly a one-time cost, not a per-frame one.
  - AMOLED means the "wasted" background pixels can be true black
    (0x0000), which costs near-zero power to display (AMOLED sub-pixels are
    literally off at black, unlike LCD backlight) — so even the one-time
    corner cost is cheap on this specific panel technology.
- Dirty-rectangle / partial-refresh tracking: LVGL already invalidates only
  the areas that changed between frames (this is what
  `LV_DISPLAY_RENDER_MODE_PARTIAL` / the v8 buffer-2 mode is *for* — it's
  not "always redraw everything in small chunks," it's "only touch what's
  dirty, in chunks no bigger than the buffer"). For a mostly-static UI
  (idle mute/volume display, occasional touch-driven change), most frames
  should have a small dirty region — the volume arc's changed segment, the
  mute icon toggling — not a full-screen redraw. This is the actual
  workhorse for keeping steady-state CPU/bus load low, more than the
  buffer-size tuning above.

## Widget/component design

- **Real constraint, not a preference, confirmed on hardware
  (2026-09-16, see "Frame cadence" above): keep every widget's animated/
  changing region small enough to plausibly fit inside one partial-flush
  band.** No anti-aliasing pattern of buffer size or update-rate tuning
  fixed tearing for a full-height sweeping test element, because with no
  real TE sync there's no way to avoid a cross-band write catching the
  scan-out mid-transit — the only lever that actually worked was never
  triggering that shape of invalidation at all. A central mute icon
  toggling and an arc slider's changed segment are both naturally
  small/localized already (see "Round-display-specific waste" above),
  which is the main reason to expect this UI to avoid the problem largely
  by construction — but any future widget idea that sweeps, scrolls, or
  animates across most of the screen height/width at once should be
  treated as a real tearing risk, not just a performance one, until
  proven otherwise on hardware.
- Mute toggle: central icon/button. LVGL button or a custom `lv_obj` with a
  draw-event callback — a custom draw is worth it here since it's the most
  frequently-interacted element and a hand-tuned icon (crisp at 1x, no
  wasted anti-aliasing budget) beats a generic themed button.
- Volume: `lv_arc` around the mute toggle is the natural LVGL widget match
  for a round display — matches the ecosystem doc's own description
  ("slider ad arco" in `src/Auris.Pod/README.md`). `lv_arc`'s built-in knob
  dragging maps directly to `ChangeStart` (press) → delta events (value
  changed) → `ChangeEnd` (release), which is also exactly where the
  Core 1→Core 0 semantic event ring buffer in `pod-multicore-interop.md`
  should hook in.
- **Pending-state visualization is a real design problem, not just
  plumbing.** Per ecosystem §5.1, Pod "never assumes its intent has taken
  effect until Service confirms it" — so the instant the user finishes a
  drag (`ChangeEnd` sent), the Pod's own local state is *provisional* until
  Service's `StateSync` confirms it. What does the arc show in that window?
  Options: (a) optimistic — show the dragged value immediately, silently
  reconcile if Service disagrees (simplest, best perceived latency, but can
  visibly "snap back" on a mismatch/error); (b) show a subtle in-flight
  indicator (dimmed arc segment, pulsing dot) until confirmed, then commit
  to solid — more honest, more animation-design work, needs a timeout/
  failure visual too; (c) hybrid — optimistic for the common/fast case,
  falling back to a visible "reverted" cue only if confirmation doesn't
  arrive within a bound (natural tie-in to the already-decided
  `change-timeout-ms` setting, src/Auris.Service/CLAUDE.md §3.8.1). This
  needs a real decision with the user, not something to bury in firmware
  code — flagging it here rather than picking for them.
- Connection/link states Nexus already needs to represent (saved-but-
  disconnected, unassociated, incompatible-firmware — §5.6, referenced via
  `docs/claude-md-context.md` §2.3) presumably need *some* on-device
  representation too, at least "no Service / unpaired" vs "connected."
  Worth confirming whether Pod's UI needs its own state machine mirroring
  Nexus's, or a reduced subset — that's a scope question, not a rendering
  one, but it affects how many distinct visual states the widget layer
  needs to support.

## Assets, animation budget, color

- RGB565 is already the vendor default and matches the panel's native
  QSPI packing (`flush_dma` sends `color_p` bytes directly, no conversion
  step) — no reason to deviate; RGB666/RGB888 would need a conversion pass
  the current BSP doesn't do and would eat into CPU budget for no visible
  gain on a UI this simple.
### Icons for the mute/volume buttons — a real choice, not a footnote

Follow-up question flagged this was under-covered — it was one line before.
There are three genuinely different techniques LVGL supports, and the
vendored `lv_conf.h` already tells us which one WaveShare's own demo
leans on:

- **Image-based icons** (`lv_img`/`lv_imgbtn`, a PNG/SVG source converted
  offline to a C array via LVGL's image converter, stored as a raw or
  RLE-compressed bitmap in flash). This is what the vendor config is set
  up for: `LV_USE_IMG 1`, `LV_USE_IMGBTN 1`, `LV_IMG_CACHE_DEF_SIZE 0` (no
  decode cache — fine, since a raw/RLE bitmap already in flash needs no
  real "decode" step, just a copy during rasterization, so caching buys
  little and costs RAM). Straightforward, matches the vendor precedent,
  each icon costs flash proportional to its pixel size regardless of how
  many icons there are.
- **Icon fonts** (pack icon glyphs — mute/unmute/speaker-levels — as a
  custom bitmap or vector font via LVGL's font converter, then render them
  with `lv_label` like text, one glyph per icon). Reuses the font
  rasterization/anti-aliasing pipeline instead of the image pipeline, and
  scales cheaply if the icon set grows (adding a glyph to an existing font
  table vs. adding a whole new image asset) — but the vendored config has
  `LV_USE_FONT_COMPRESSED 0` and no evidence of a custom icon-font build
  anywhere in the demo, so this would be new tooling (a font-generation
  step for a handful of custom glyphs) for a UI that only needs a handful
  of fixed icons. Not obviously worth the tooling overhead for this specific
  icon count — image-based is simpler for "a few fixed icons that rarely
  change."
- **Procedural/vector drawing** (draw the mute icon with `lv_draw_line`/
  `lv_draw_arc` primitives directly in a custom draw callback — e.g. a
  speaker shape as a few lines/triangles, a "muted" slash as a line
  overlay). Zero asset storage at all, trivially recolorable/animatable
  (a slash-in animation on mute is just an animated line, no image
  swap needed), but more custom drawing code per icon and more fiddly to
  get pixel-crisp at this display's DPI (`LV_DPI_DEF 130` in the vendor
  config) than a hand-authored bitmap.
- `LV_USE_FREETYPE 0`, `LV_USE_TINY_TTF 0`, `LV_USE_IMGFONT 0` — the vendor
  config disables all the heavier font-rendering options (TrueType/vector
  font loading, using arbitrary images as font glyphs). No reason to enable
  any of these for a fixed, small, known-at-build-time icon set — they
  exist for dynamic/user-supplied content, which this UI doesn't have.

Leaning toward **image-based for the fixed icon set, procedural for the
mute-state transition itself** (e.g., render the base speaker icon as an
image, animate a drawn slash line across it rather than swapping between
two image states) — gets the simplicity of the vendor-proven image path
for static assets while keeping the one interactive transition cheap and
smooth without needing an animated image format. Worth discussing rather
than deciding — this is genuinely a matter of taste/effort trade-off, not
a hardware constraint like the buffer-size or bus-throughput questions
above.

- Flash budget: whichever approach, keep only the glyph ranges/icons
  actually used (no full Unicode Montserrat tables — the vendor config
  already does this selectively, per-size opt-in flags around line 364 of
  `lv_conf.h`) — flash is more abundant than SRAM here but not infinite,
  worth tracking once real assets exist.
- Animation: LVGL's animation engine driving the volume arc's easing/mute
  icon transitions needs to stay inside the per-frame CPU budget implied by
  the dirty-rect approach above — worst case is a full-arc sweep animation,
  which is exactly the "how big should the partial buffer be" tuning
  question to measure on hardware.

## Open questions to discuss

- Buffer band height: start from the vendor's 1/8-screen precedent, tune
  from there once real UI + animation load exists.
- v8 vs v9 — leaning v8 for v1, revisit later.
- Pending/optimistic-state visualization (a/b/c above) — needs the user's
  call, it's product behavior, not implementation detail.
- Whether Pod needs its own reduced connection-state visual machine at all,
  or defers that entirely to "just show last-known state, dim if stale."
