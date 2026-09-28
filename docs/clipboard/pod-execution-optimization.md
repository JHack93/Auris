# Pod code/execution optimization — brainstorm

Independent brainstorm (2026-09-15), not a decision. Where this overlaps
`pod-multicore-interop.md` and `pod-display-rendering.md` I've tried not to
duplicate — this file is specifically the "how do we spend CPU/flash/SRAM
cycles carefully" angle, given the resource budget those two files already
established (520 KB SRAM total, no PSRAM, ~75 MB/s display bus that turns
out not to be the bottleneck).

Per the user's own coding-style preference: this is exactly the kind of
target (resource-constrained MCU) where **maximum optimization beats
abstraction** — the opposite default from the Blazor/microservice work. The
notes below lean into that.

## Flash execution (XIP) and where code should actually live

RP2350 executes from external QSPI flash via XIP (execute-in-place) with a
cache in front of it. A cache miss during flash execution stalls the CPU —
and it's already visible in the vendor code that this matters: the DMA
flush-done callback in `libraries/bsp/bsp_cd5300.c` is deliberately marked
`__no_inline_not_in_flash_func(flush_dma_done_cb)`, i.e. WaveShare placed a
time-critical ISR body in SRAM on purpose rather than leaving it in flash.
That's a real, working precedent to extend, not a technique to introduce
from scratch:

- Anything on a true hot path — both cores' ISRs (DMA-done, GPIO/touch IRQ,
  doorbell IRQ), the cross-core ring-buffer push/pop, `tud_task()`'s
  innermost dispatch if it turns out to matter — is a candidate for
  `__not_in_flash_func`/`__no_inline_not_in_flash_func`.
- Don't blanket-apply it: SRAM is the scarcer resource here (520 KB total,
  already tight per the display buffer math), flash is comparatively
  abundant. Move only what's actually measured to matter (ISRs, tight
  inner loops), not whole subsystems, or the optimization inverts into a
  regression.
- LVGL's own draw/rasterization code is large and not a realistic
  candidate to move wholesale into SRAM — it should stay XIP and rely on
  the flash cache behaving reasonably for sequential-ish access patterns
  during a draw call. Worth profiling rather than assuming either way once
  there's real UI to measure.

## Compiler/linker

- `-O2` as the default target; reserve `-Os` for anything genuinely
  flash-space-constrained (unlikely to bind here — this isn't the
  microcontroller-as-cost-optimized-mass-production case, it's "make the
  one device feel fast") and `-O3`/`-Ofast` only for isolated, measured
  hot loops (rasterization inner loops, if profiling shows LVGL's software
  renderer is the bottleneck) — `-Ofast` in particular relaxes IEEE FP
  semantics, fine for UI math, not something to apply globally without
  checking it doesn't break anything relying on exact FP behavior.
- LTO (`-flto`): real payoff for a project this size (BSP + LVGL + TinyUSB +
  protocol + application code all linked together) — cross-TU inlining and
  dead-code elimination both matter more here than in a typical desktop
  build. Cheap to turn on, worth doing from day one rather than bolting on
  later.
- Link-time dead code stripping (`--gc-sections`, `-ffunction-sections
  -fdata-sections`) — LVGL and TinyUSB both ship far more than Auris Pod
  will use (full widget library, full USB class support); make sure
  unused widgets/classes actually get stripped rather than assumed to be.

## PIO and DMA — what's already spoken for, what's free

- RP2350 has **3 PIO blocks × 4 state machines = 12 total** (up from
  RP2040's 2×4=8). The display path uses exactly one SM on one PIO block
  (`libraries/bsp/pio_qspi.c`). That leaves 11 SMs across the other two
  blocks with no claim on them yet — real headroom, but I don't have a
  concrete second use for this specific device right now (touch and I2C
  already use the hardware I2C peripheral, not bit-banged; USB uses the
  hardware USB controller via TinyUSB, not PIO). Noting the headroom exists
  rather than inventing a use for it.
- DMA: already used for the display flush (PIO-fed) — extend the same
  "kick a transfer, get an IRQ when done, never busy-wait" pattern to
  anything else that becomes bandwidth-heavy, rather than adding blocking
  transfers as shortcuts under time pressure later.
- RP2350's 10 independent SRAM banks mean concurrent accesses from
  different bus masters (CPU0, CPU1, the display DMA, USB's own DMA) don't
  necessarily contend if they land in different banks — but I don't have
  confirmed, precise knowledge of how address-to-bank striping works on
  this chip or how much manual control the linker/allocator actually gives
  over it. Flagging as a "worth researching/measuring before assuming a
  benefit" item rather than asserting a technique that may not pan out.

## Memory: static allocation and LVGL's own heap

- WaveShare's vendored `lv_conf.h` sets `LV_MEM_SIZE (48*1024)` — LVGL's
  own internal heap for object/style/animation allocations, separate from
  the display draw buffers (`pod-display-rendering.md`). That number was
  tuned for WaveShare's own demo UI, not Auris Pod's — needs re-measuring
  once the real widget tree (mute toggle + arc + whatever connection-state
  indicator) exists, but it's a sane starting point rather than a guess
  from zero.
- Favor static/pool allocation over ad hoc `malloc` outside LVGL's own
  arena wherever the object count is fixed and known (which it mostly is
  here — a small, fixed UI, not a dynamic document/list). Avoids heap
  fragmentation risk on a device that's meant to run indefinitely without
  reboot (aside from the watchdog-driven reboot path in
  `pod-multicore-interop.md`, which is a deliberate recovery mechanism, not
  something to rely on for routine fragmentation cleanup).
- Both cores' stacks, the two render buffers (~54 KB each per the vendor
  precedent), LVGL's heap (~48 KB+), USB buffers, and protocol/state structs
  all draw from the same 520 KB. Worth keeping a running budget table once
  real numbers exist rather than discovering the overrun at link time —
  cheap to set up now as a spreadsheet/comment block, saves a scramble
  later.

## Fixed-point vs FPU

Cortex-M33 has a hardware single-precision FPU, so float isn't free-but-
software-emulated the way it would be on a plain M0/M0+ — LVGL's animation
easing and arc math using `float` internally is not the obvious problem it
would be on a cheaper core. Not worth pre-emptively converting to
fixed-point without a profiler pointing at it. If profiling later shows a
specific hot loop (e.g. a custom draw callback doing per-pixel math) is
FPU-bound, fixed-point is the fallback — but starting from "trust the FPU,
measure before optimizing" fits the actual hardware here better than
applying microcontroller-general folklore that assumes no FPU.

## Profiling and logging without disrupting timing

Covered in more depth in `pod-multicore-interop.md`'s debugging section
(RTT/UART over `printf`-via-USB, since there's no CDC serial in this
protocol). The optimization-specific angle: use the Cortex-M33's cycle
counter (DWT) for actual hot-path measurement rather than guessing from
code inspection — cheap, non-intrusive, and the only way the buffer-size
and band-height tuning questions raised in `pod-display-rendering.md` get
answered with real numbers instead of vendor-precedent guesses.

## Flash/binary size budget

Not urgent architecturally, but worth deciding early which RP2350
flash-size module variant the board actually carries (varies by SKU) so
LVGL's asset budget (fonts, icons) has a known ceiling rather than being
discovered at `.uf2` build time. Low priority relative to the SRAM/CPU
questions above, listed for completeness.

## Rendering speed-up backlog (2026-09-28)

Parked for when there is time to try — nothing here is decided or implemented. Context: the settings panel
drag (Pod `CLAUDE.md` §4.11) had to drop the main screen underneath and the fade to become usable, and still
visibly drops frames. The frame rate tracked how much blending there was, not how much was sent, and the flush
is already DMA'd and overlapped with rendering (two 28-line bands, ~5.8 ms per full frame on the bus) — so the
limit is **CPU-side rasterization on Core 1**, not the display link. These are the attempts to make before
considering new hardware (an ESP32-S3 port was discussed: same partial rendering in internal RAM, estimated
rasterization 1.5–2.5× as fast, not a guaranteed steady frame rate; an ESP32-P4 is out — only large non-OLED
round panels).

Measure first, one variable at a time, with the DWT cycle counter / `POD_PERF_MONITOR`: render time vs flush
time per frame during the drag, so each attempt below reports a number.

1. **Hot draw code in RAM.** LVGL runs from flash (XIP); a cache miss in the blend/fill inner loops stalls the
   CPU. Move only those loops (`__not_in_flash_func` / a linker section for LVGL's `lv_draw_sw_blend*` and
   fills), not LVGL wholesale. This reverses the "LVGL stays XIP" line above, whose premise (SRAM is scarce)
   no longer holds — RAM use is under half. Fonts and images stay in flash.
2. **Raise the system clock.** 150 MHz is the rated figure; 200–250 MHz is commonly stable, possibly with a
   small core-voltage bump through the SDK. Linear gain if CPU-bound. Check the PIO QSPI clock divider and the
   flash (XIP) clock divider still land within spec after the change.
3. **Software rotation cost.** In 90°/270° `flush_cb` transposes every band pixel by pixel on Core 1, and 180°
   reverses it in place (`src/ui/lv_port.c`, Pod §4.12) — a full extra pass over every redrawn pixel that
   does not overlap with rasterization. Measure the drag at orientation 0 vs 90° first; if it matters, move the
   transpose into RAM, make it word-wise, or look for a DMA-based transpose.
4. **Snapshot the panel.** Render the settings panel once into an image (`lv_snapshot`) and move that image
   during the drag, instead of redrawing its widgets every frame. Sized to the panel, not the full screen.
   **Dropped 2026-09-28:** the panel is a full-screen disc, 434 KB as RGB565 and ~650 KB with the alpha its
   round edge needs, against ~117 KB of free RAM. Replaced by a design change (user): a page hides the panel
   while it is open, so a page's slide draws over black instead of over the panel (Pod CLAUDE.md §4.11).
   Judged smoother on the panel; not in the frozen benchmark, whose "Page over panel" still draws the overlap.
5. **LVGL 9.** Faster software renderer; costs a migration (Pod §4.4 keeps it cheap by the one-file rule).
   Most expensive of the five, last.

Items 1–3 are cheap and would carry over to an S3 port unchanged (1, 3) or in kind (2).

### Measurements

Taken with the render benchmark (Settings panel → BENCH, Dev builds only; `src/ui/render_bench.c`). Every
frame is forced, so these are the COST of a frame, not a frame rate. All in ms. Scenarios: panel slide (59
frames, ~120k px each), the same at 90°, a page sliding sideways over the main screen (59, ~113k), the volume
arc 0→100→0 (99, ~4k), the whole main screen redrawn (30, ~217k). "Page slide" slides over the main screen, which never happens in
use (a page always opens from the panel), so a sixth scenario, "Page over panel", was appended after the baseline
to measure the real case; the original is kept unchanged for comparability. Record each attempt as a new block, one
change at a time, on a Dev-Release.

**Baseline — 2026-09-28, Dev-Release 0.2.0 at 150 MHz, Service connected, no change applied.** The test is
frozen from this run on: the six scenarios below and the summary layout change only on the user's explicit
request.

| Scenario | Avg | 95th | Best | Worst | Draw | Bus | Rotate |
|---|---|---|---|---|---|---|---|
| Panel slide | 49.7 | 95.8 | 6.4 | 96.5 | 49.3 | 0.3 | 0.0 |
| Panel slide 90 | 59.2 | 113.1 | 7.8 | 114.0 | 50.4 | 0.6 | 8.2 |
| Page slide | 87.5 | 157.4 | 14.0 | 158.3 | 87.2 | 0.3 | 0.0 |
| Arc sweep | 8.1 | 10.0 | 6.5 | 10.9 | 8.0 | 0.1 | 0.0 |
| Full redraw | 94.7 | 94.9 | 94.4 | 95.1 | 94.3 | 0.5 | 0.0 |
| Page over panel | 90.6 | 154.3 | 10.6 | 155.7 | 90.3 | 0.3 | 0.0 |

**The same scenarios move by up to ~15% between builds whose rendering code did not change.** The five
original scenarios were identical in the previous build (the one below), which differed only in benchmark and
summary-page code that does not run while frames are timed — yet the full redraw went 110.7 → 94.7 ms and the
panel slide 47.0 → 49.7. Within one build, runs agree to ~0.5%. So the variation is how the code lands in flash
(XIP cache hits and misses in LVGL's draw loops), not measurement noise. Consequence: **an attempt that moves
the numbers by less than ~15% cannot be told apart from relinking.** Item 1 (hot draw loops in RAM) removes
that sensitivity as well as the stalls, so it goes first; every later attempt is then measured against item 1's
result, not against this table.

**Item 1 — hot draw code in RAM, 2026-09-28, Dev-Release 0.2.0 at 150 MHz.** LVGL's blend, mask, rect, arc,
letter, sw-core, area, mem, math and font-lookup files plus `lv_port.c` moved to SRAM through an override of
pico-sdk's `default_text_excludes.incl` (`src/Auris.Pod/linker/`); 35.7 KB of RAM.

| Scenario | Avg | 95th | Best | Worst | Draw | Bus | Rotate | Avg vs baseline |
|---|---|---|---|---|---|---|---|---|
| Panel slide | 32.2 | 60.4 | —¹ | 60.7 | 31.8 | 0.4 | 0.0 | −35% |
| Panel slide 90 | 41.0 | 76.5 | 6.0 | 76.9 | 32.6 | 0.7 | 7.8 | −31% |
| Page slide | 45.8 | 84.0 | 6.4 | 84.8 | 45.4 | 0.4 | 0.0 | −48% |
| Arc sweep | 3.3 | 4.2 | 2.7 | 4.5 | 3.1 | 0.2 | 0.0 | −59% |
| Full redraw | 43.9 | 44.0 | 43.7 | 44.0 | 43.4 | 0.5 | 0.0 | −54% |
| Page over panel | 54.0 | 98.6 | 5.0 | 99.7 | 53.6 | 0.4 | 0.0 | −40% |

¹ Reported as 54.8, which cannot be a best frame above the average; a transcription slip, left out.

Every scenario gained far more than the ~15% build-to-build swing, so the result is real. Rotation is unchanged
(~8 ms): its transpose now runs from RAM too, so its cost is memory access pixel by pixel, not code fetch —
item 3 stands. Whether the swing itself is gone is checked by a second build with identical code at different
flash addresses (`-falign-functions=64`), below.

**Item 1, stability check — the same code built with `-falign-functions=64`.** Not a candidate build; it exists
only to move code to different addresses.

| Scenario | Avg | 95th | Best | Worst | Draw | Bus | Rotate | Avg vs item 1 |
|---|---|---|---|---|---|---|---|---|
| Panel slide | 27.8 | 51.9 | 4.8 | 52.1 | 27.4 | 0.4 | 0.0 | −14% |
| Panel slide 90 | 36.6 | 67.9 | 5.7 | 68.2 | 28.1 | 0.7 | 7.8 | −11% |
| Page slide | 40.5 | 74.0 | 6.3 | 74.5 | 40.1 | 0.4 | 0.0 | −12% |
| Arc sweep | 3.1 | 3.8 | 2.6 | 4.1 | 2.9 | 0.2 | 0.0 | −6% |
| Full redraw | 39.0 | 39.1 | 38.9 | 39.2 | 38.5 | 0.5 | 0.0 | −11% |
| Page over panel | 47.0 | 85.5 | 5.1 | 86.6 | 46.6 | 0.4 | 0.0 | −13% |

The build-to-build swing is **not** gone: identical code is 6–14% faster at other addresses. The check is also
confounded, which is a flaw of the probe, not a finding: padding every function to 64 bytes moves the flash
code AND realigns the code now in RAM, and alignment alone changes how fast a loop is fetched. So it cannot say
how much of the 11% is the remaining flash code (LVGL's object, style and refresh logic are still XIP) and how
much is alignment of the RAM code.

**Item 1b — all of LVGL's code in SRAM (experiment), 2026-09-28, Dev-Release 0.2.0 at 150 MHz.** The linker
override excludes the whole of `liblvgl.a` (plus `lv_port.c`) from flash: ~170 KB more code in RAM, ~164 KB of
RAM left free. No LVGL code runs from flash while a frame is drawn.

| Scenario | Avg | 95th | Best | Worst | Draw | Bus | Rotate | vs item 1 | vs baseline |
|---|---|---|---|---|---|---|---|---|---|
| Panel slide | 21.3 | 39.9 | 3.5 | 40.3 | 20.8 | 0.5 | 0.0 | −34% | −57% |
| Panel slide 90 | 29.6 | 55.2 | 4.2 | 55.8 | 21.5 | 0.6 | 7.5 | −28% | −50% |
| Page slide | 31.9 | 58.7 | 5.2 | 59.3 | 31.5 | 0.4 | 0.0 | −30% | −64% |
| Arc sweep | 2.5 | 3.1 | 2.1 | 3.3 | 2.3 | 0.2 | 0.0 | −24% | −69% |
| Full redraw | 30.9 | 30.9 | 30.8 | 30.9 | 30.2 | 0.7 | 0.0 | −30% | −67% |
| Page over panel | 36.8 | 67.4 | 4.0 | 68.4 | 36.5 | 0.4 | 0.0 | −32% | −59% |

LVGL's per-frame logic (object tree walk, style lookup, refresh) was costing about as much from flash as the
draw loops were: moving it gained another ~30% on every scenario.

**Item 1b stability check — the same code at 64-byte function alignment.** Every average within 1.4% of the
normal build (panel slide 21.6, at 90° 29.9, page slide 32.1, arc 2.5, full redraw 31.0, page over panel
37.2), the aligned one marginally slower rather than faster. So:

- **The build-to-build swing is gone.** With no LVGL code in flash, where code lands no longer matters; later
  attempts can be judged against item 1b directly, and a difference beyond ~2% is real.
- **The 6–14% the item 1 probe showed was flash layout, not alignment.** Function alignment buys nothing and
  is not worth adopting.

**Temperature reference at 150 MHz (2026-09-28), for item 2.** The chip's own sensor (uncalibrated; a fixed
per-unit offset of a few °C, so compare runs rather than trust absolutes), read as averages of 32 conversions
(Info page) and 8 per frame (benchmark), Service connected. Room 23 °C; case/display surface 27.7 °C by IR
thermometer (default emissivity). Die idle about 36 °C (5-minute peak 37.2); benchmark averages 37.5–37.8 °C,
peaks 38.4–38.5 °C across all scenarios. So about 13 °C die over ambient at idle, and the benchmark adds only
about 2 °C — heat is dominated by the Pod simply being on (panel included), not by rendering.

**Item 1b is the new reference** for every attempt below.

**Item 2 — 200 MHz, Dev builds only (2026-09-28), on top of item 1b.** PLL 1200 MHz / 6 / 1, core 1.15 V, display
bus at 50 MHz (whole divider 2; the exact 1.33 would jitter SCLK), flash unchanged (set by the boot ROM). Idle die
about 38 °C against 36 °C at 150 MHz.

| Scenario | Avg | 95th | Best | Worst | Draw | Bus | Rotate | Avg vs 1b | Draw vs 1b |
|---|---|---|---|---|---|---|---|---|---|
| Panel slide | 16.8 | 30.3 | 3.3 | 30.8 | 15.7 | 1.1 | 0.0 | −21% | −25% |
| Panel slide 90 | 26.3 | 48.7 | 3.8 | 49.2 | 16.4 | 4.4 | 5.6 | −11% | −24% |
| Page slide | 26.7 | 48.5 | 4.4 | 48.9 | 26.2 | 0.5 | 0.0 | −16% | −17% |
| Arc sweep | 2.1 | 2.5 | 1.7 | 2.7 | 1.7 | 0.3 | 0.0 | −16% | −26% |
| Full redraw | 24.6 | 24.6 | 24.5 | 24.6 | 22.8 | 1.8 | 0.0 | −20% | −25% |
| Page over panel | 30.4 | 54.9 | 3.4 | 55.7 | 29.9 | 0.5 | 0.0 | −17% | −18% |

- **Drawing scaled with the clock** (−25% expected from 150 → 200) on the panel slide, arc and full redraw.
  The two page scenarios gained less (−17/−18%); unexplained, and they are the text-heavy ones — font data is
  still read from flash, whose speed the boot ROM fixes, which would fit, but this is not measured.
- **The slower display bus now shows.** At 50 MHz a full frame takes ~17 ms on the bus against ~23 ms of
  drawing, so the overlap that hid it is nearly used up (full redraw bus 0.5 → 1.8 ms). At 90° it is worse:
  bus 0.6 → 4.4 ms, because the rotated path sends many small chunks and, with the transpose itself now
  faster, waits on each transfer. That ate half of the 90° gain (−11% overall against −24% drawing).
  Repeatable across two runs. The rotated path only splits a band into chunks because its rotation buffers
  are 4 KB; a rotated band is still one 28 × 466 window, so band-sized buffers would send it in one transfer
  overlapped with drawing, as at 0° — item 3.
- **Temperature, same conditions as the 150 MHz reference:** idle about 38 °C (+2), benchmark averages
  38.7–39.0 °C (+1.2), peaks 39.4–39.7 °C (+1.1). Thermally a non-event: the rise under load is no larger than
  at 150 MHz, and the whole offset looks like the voltage step rather than the clock. What remains before
  trusting 200 MHz is stability over a long soak, not heat.

**Item 2 at 220 MHz — evaluated, not a default (2026-09-28).** PLL 1320 MHz / 6 / 1, same 1.15 V, display bus
55 MHz.

| Scenario | Avg | 95th | Best | Worst | Draw | Bus | Rotate | Avg vs 200 MHz |
|---|---|---|---|---|---|---|---|---|
| Panel slide | 15.2 | 27.5 | 3.0 | 28.0 | 14.3 | 1.0 | 0.0 | −10% |
| Panel slide 90 | 24.0 | 44.3 | 3.5 | 44.9 | 14.9 | 4.0 | 5.1 | −9% |
| Page slide | 24.3 | 44.1 | 4.0 | 44.6 | 23.9 | 0.5 | 0.0 | −9% |
| Arc sweep | 1.9 | 2.3 | 1.5 | 2.4 | 1.6 | 0.3 | 0.0 | −10% |
| Full redraw | 22.4 | 22.4 | 22.3 | 22.4 | 20.7 | 1.6 | 0.0 | −9% |
| Page over panel | 27.7 | 50.0 | 3.1 | 50.6 | 27.2 | 0.5 | 0.0 | −9% |

Flash, read later on the Info page: the boot ROM's divider is 3, so 73.3 MHz at 220 (50 at 150), far inside the
part's 133 MHz. Exactly the clock ratio (220/200 = −9%) everywhere, bus included: the 90° wait only shrank with it (4.4 →
4.0 ms), as expected from a ratio problem. Benchmark temperature peak 40.4 °C, +0.7 over 200 MHz at the same
voltage.

**Item 3, step A — one transfer per rotated band (220 MHz, 2026-09-28).** Band-sized rotation buffers
(2 × 26 KB, +44 KB RAM, ~119 KB left free); the transpose itself unchanged.

| Scenario | Avg | 95th | Best | Worst | Draw | Bus | Rotate | Avg vs 220 MHz |
|---|---|---|---|---|---|---|---|---|
| Panel slide 90 | 20.0 | 36.4 | 3.6 | 37.0 | 14.2 | 0.7 | 5.1 | −17% |

Bus wait 4.0 → 0.7 ms, now the same as at 0°: the transfer hides behind the next band's drawing again.

**Item 3, step B — 2 × 2 block transpose (220 MHz, 2026-09-28).** Two 32-bit reads and two 32-bit writes per four
pixels instead of eight 16-bit accesses; checked on the host against the per-pixel loop for every even band size
and both quarter turns.

| Scenario | Avg | 95th | Best | Worst | Draw | Bus | Rotate | Avg vs step A |
|---|---|---|---|---|---|---|---|---|
| Panel slide 90 | 17.1 | 30.9 | 3.3 | 31.4 | 14.2 | 0.9 | 2.0 | −15% |

Rotation 5.1 → 2.0 ms (−61%, better than the ~−45% the access count alone predicted). Bus wait rose slightly
(0.7 → 0.9 ms): with a shorter transpose, a band reaches the bus sooner after the previous one. Panel slide at 90°
is now 17.1 ms against 15.2 at 0°: rotation costs about 2 ms a frame, from about 9 before item 3.

**Item 3, step C — the panel driver in RAM (220 MHz, 2026-09-28).** `co5300.c` and `qspi_pio.c` added to the linker
override, 2 KB. **No measurable change on any scenario**: the flush path runs 10–17 times a frame, so it never
left the XIP cache. Kept anyway (user's call) as cache relief rather than for a gain — it frees the cache for
the code still in flash (TinyUSB, the protocol, the UI callbacks), which the benchmark cannot measure. Not an
exception to §6.1's "only measured hot paths move" by accident: it is recorded here as unmeasured on purpose. Items 2–4 remain; rotation (~7.5 ms, a quarter of a
90° panel-slide frame) is now the largest single cost that is not drawing.

Previous build, before the sixth scenario (two runs agreeing within ~0.5%; the second run's figures):

| Scenario | Avg | 95th | Best | Worst | Draw | Bus | Rotate |
|---|---|---|---|---|---|---|---|
| Panel slide | 47.0 | 90.6 | 5.9 | 91.2 | 46.6 | 0.4 | 0.0 |
| Panel slide 90 | 56.6 | 108.0 | 7.4 | 109.0 | 47.7 | 0.6 | 8.2 |
| Page slide | 96.6 | 171.9 | 19.5 | 172.6 | 96.2 | 0.4 | 0.0 |
| Arc sweep | 9.3 | 11.5 | 7.1 | 12.9 | 9.2 | 0.1 | 0.0 |
| Full redraw | 110.7 | 110.9 | 110.3 | 111.0 | 110.2 | 0.5 | 0.0 |

What it says:

- **The bus is never the limit** (≤0.6 ms a frame): it is all drawing on Core 1, confirming the premise above.
- **Rotation at 90° costs ~8 ms a frame** on top of drawing — item 3, now with a number.
- **The page slide is the worst case** and the likely cheapest win: the main screen is still drawn under a
  page every frame, which the panel's vertical slide already avoids (`main_screen_set_covered`).
- **Drawing runs at ~0.5 µs per pixel** on a full redraw (110 ms / 217k px).
- An earlier build of the same benchmark, before the summary page was redesigned, appeared up to ~60% faster.
  Only the summary page's code changed between the two, and it does not run during measurement, so the
  difference is either how the code landed in flash (XIP cache behaviour — item 1's territory) or the earlier
  numbers being read off a clipped photo. Unconfirmed; this baseline is the reference from here on.

## Open questions to discuss

- Concrete SRAM budget table once the widget tree and buffer sizes are
  real — currently only bounded qualitatively ("tight, watch it").
- Whether the RP2350 SRAM-banking behavior is worth designing around
  deliberately, or is a "nice if it falls out naturally, not worth chasing"
  item — I don't have enough confirmed detail to recommend either way yet.
- Re-tune `LV_MEM_SIZE` once real widgets exist instead of keeping the
  vendor demo's 48 KB by default.
