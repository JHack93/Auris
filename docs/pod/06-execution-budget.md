# 6. Execution & Resource Budget

On this resource-constrained MCU, **performance and footprint come first and abstraction is earned** ([root §10.1](../../CLAUDE.md)). The rule for every optimisation: **measure first, one variable at a time** (render benchmark, §6.6), and keep only what the numbers support. Rendering is CPU-bound on Core 1, never bus-bound.

## 6.1 Code placement (XIP vs SRAM)

RP2350 executes from external QSPI flash via XIP with a cache in front; a miss stalls the CPU. **All of LVGL's code runs from SRAM** (2026-09-28), plus `src/ui/lv_port.c`, the panel driver (`co5300.c`, `qspi_pio.c`) and the panel delivery (`panel_delivery.c`, Core 0's transpose) — ~170 KB. RAM free with everything allocated: 98.0 KB in Release, 88.7 KB in Dev-Release (2026-10-11, 44-line bands). Placed by an override of one pico-sdk linker include, `linker/default_text_excludes.incl`, never by editing LVGL. Fonts and other read-only data stay in flash; other code (TinyUSB, protocol, UI callbacks) stays XIP.

Why the whole library and not only the draw loops: moving only the blend/mask/rect/arc/letter/font loops (35.7 KB) gained 31–59%, but left identical code moving by 6–14% between builds depending on where the rest landed in flash. LVGL's per-frame logic (object-tree walk, style lookup, refresh) cost about as much from flash as the draw loops; moving it all gained another ~30% and **removed the build-to-build swing** (a 64-byte-alignment rebuild then stayed within 1.4%). So with no LVGL code in flash, a difference beyond ~2% between builds is real. Function alignment buys nothing. The panel driver's move measured no gain (its flush path never left the cache) and is kept on purpose as cache relief for the code still in flash. The earlier premise "SRAM is the scarcer resource" was checked against the planned Bulk features (tunables, firmware update), which need well under 20 KB between them.

## 6.2 Compiler/linker defaults

`-O2` default (Release); `-Os` only if flash ever binds (it does not); `-O3`/`-Ofast` only for isolated, measured hot loops (`-Ofast` relaxes IEEE semantics). LTO on. `--gc-sections`/`-ffunction-sections`/`-fdata-sections` on — confirm unused LVGL widgets and TinyUSB classes are really stripped rather than assume it. Debug is `-O0` ([§7.2](07-toolchain-build.md)).

## 6.3 PIO/DMA headroom and SRAM banks

RP2350 has 12 PIO state machines (3 blocks × 4); the display uses one. The 11 others are headroom, not a reason to invent a use. DMA is used for the display flush with the "kick a transfer, get an IRQ, never busy-wait" pattern — extend that to any future bandwidth-heavy need rather than adding blocking transfers.

**SRAM-bank striping cannot be designed around** (settled 2026-09-20). `SRAM_STRIPED_BASE` is `0x20000000` and `SRAM_STRIPED_END` `0x20080000`: the whole 512 KB of banks 0–7 exists *only* as the striped alias, consecutive words in consecutive banks (RP2040's non-interleaved alias at `0x21000000` is not carried forward). Any allocation bigger than a word spans all eight banks; no placement attribute changes that. The two individually addressable banks are SRAM8/SRAM9 (`0x20080000`/`0x20081000`, 4 KB each), already the SDK's `__scratch_x`/`__scratch_y`. And there is no lock to avoid: bank arbitration is combinational logic, stalling a master only when two hit the *same* bank in the *same* cycle; striping is the mitigation, and dedicating a bank to the display DMA would make its contention worse.

## 6.4 Memory budget

520 KB SRAM total, no PSRAM, for both cores' stacks, draw buffers, LVGL's heap, the code moved to RAM (§6.1), USB buffers and all state. `LV_MEM_SIZE` is 72 KB provisionally ([§4.11](04-display-rendering.md)); measured use 14% with the settings panel built, 29% with the Info page open while it carried the diagnostics (now on the developer tools), 2% fragmentation — it could drop by ~40 KB while keeping twice the peak, left as is while RAM is not short. Favour static/pool allocation over `malloc` outside LVGL's arena (fixed object counts, a device meant to run indefinitely). Flash: 16 MB part ([§9.3](09-runtime-tunables.md)), image bounded to one 2040 KB slot ([§10.4](10-firmware-update.md)), today ~18% of it.

## 6.5 FPU vs. fixed-point

The Cortex-M33 has a hardware single-precision FPU, so LVGL's `float` easing and arc math are not the problem they would be on an M0. No pre-emptive fixed-point conversion without a profiler pointing at a specific hot loop.

## 6.6 Profiling and the render benchmark

**The render benchmark** (built 2026-09-28, suite rebuilt 2026-10-11 on the user's request) is the measuring stick for rendering work: Dev Tools hub → BENCH → Start, in Debug and Dev-Release builds only ([§7.2](07-toolchain-build.md)). Code: `src/ui/render_bench.c`.

- **What a scenario is.** A script of what a user does — press, move, hold, release, wait for what that set off to settle, and *scroll*, which on any page taller than the screen strokes to its far end and flicks back with momentum (a page that fits skips it). The script is played through the real touch path (`lv_port_bench_touch` feeds LVGL's input read), so the handlers, the release rules and momentum are the ones a finger meets; the panel's real samples are dropped meanwhile. The main screen is held controllable with a fixed name and alias, and what its gestures would emit is dropped, so nothing reaches Service. Each scenario starts from the bare main screen at 0°, English, brightness 80 / idle 50 / 30 s, and must end with every page and the panel closed; one that stops short (a target not on screen) is marked *stopped* and its bundle reported as not comparable. Settings are the user's again when the run ends, and nothing is committed to flash during it.
- **Deterministic.** LVGL runs on the benchmark's own clock (`lv_port_tick_ms`), advanced 16 ms per frame, with its input timer paused and its refresh held: every frame is forced (`lv_port_bench_frame`), and animations, momentum, page timers and gesture speeds do the same work on every run whatever each frame cost. Figures are the *cost* of a frame, not a frame rate; only frames that drew something are counted. **The Normal bundle's frame counts repeat exactly** (415 on two runs, 2026-10-11). **The Dev bundle's do not** (569, then 565): the dev pages show live readings and redraw a label only when its text changes (`set_label`), so how many frames they draw depends on how many readings changed; compare Dev on its times. Freezing their data was declined, since the pages would then never change, which is not what they do.
- **Back to back, not paced** (2026-10-11). Frames run as fast as they draw — Core 1's loop skips its tick sleep during a run — and the benchmark's clock ends ahead of the real one; `lv_port_bench_end` then moves LVGL's clock forward by that lead, so it never goes back. Pacing on real time had put idle time between frames, which only made the run longer and let the chip cool. A frame ends when its last band is handed to the delivery, not when that band is on the panel: the tail goes out while the next step runs, as after any refresh, and a frame that finds it still going waits for it in `wait_cb`, counted as *bus*.
- **The refresh is held in `refr_timer_cb`, not by pausing its timer**: LVGL resumes a paused refresh timer on every invalidation (`lv_refr.c`, `_lv_inv_area`), so in the first runs each scripted change was drawn by LVGL's own refresh, unmeasured, and the benchmark's frame found nothing left. *Volume* recorded no frame at all, and the bundles counted 246 / 263 frames where 415 / ~567 were drawn.
- **Normal bundle** (what a release does): *Volume* (arc 50 → 90 → 10 → 50), *Mute* (toggle twice), *Settings panel* (pull open, swipe closed), *Brightness* (Display page, drag the slider down and back), *Language* (switch and switch back), *Info*, *Rotate* (four quarter turns from the panel, Core 0's transpose). **Dev bundle**: *Dev Tools* (hub), *LINK page*, *INPUT page*, *DRAW page*, *SYSTEM page* (each opened from the hub, scrolled, watched refreshing for 1 s, left the way in), *Dev controls* (Freeze/Live, Stop/Start; Reset is left out, as it would wipe the figures a developer may be watching).
- **Figures.** Per bundle, over every drawn frame of its scenes together: frames, time drawn, average, 95th and 99th percentile, worst, best (percentiles from a 0.25 ms histogram), the share of frames at 60 fps, 30 fps and slower, the split into drawing, bus wait and rotation from counters in `lv_port.c` (since 2026-10-11 *bus* is Core 1's wait for the delivery and *rotate* Core 0's transpose, in parallel), pixels per frame and chip temperature. Per scene: frames, average, 95th, worst and pixels, for setting the scenes side by side.
- **The summary** is a carousel (§4.11): *Close · Run · Normal · Normal scenes · Dev · Dev scenes · Close*, opening on *Run* (build, firmware, clock, whether Service was connected, the frame-time colours). Each page scrolls if it is tall; the blank end pages hold the Close button, which returns to the Dev Tools hub.
- **Dev builds carry the draw profile's wrappers** (~3 ms a scrolling frame, below), in both bundles alike: Release frames are lower than the benchmark shows.

**The suite is frozen** — scenarios and the summary change only on the user's explicit request, appended rather than inserted, so every result stays comparable. Record each attempt as a new row, one change at a time, on a Dev-Release, Service connected. **The average is the first figure** for judging a step or a scene; the worst is a single frame and does not pick a target on its own (user, 2026-10-12).

**Results, second suite** (average / 95th ms per frame, Dev-Release, Service connected):

| Step | Normal | Dev |
|---|---|---|
| Baseline, 2026-10-11 (220 MHz, 0°; the Pod test bench in Service's place) | 9.8 / 22.5 (99th 23.5, worst 28.9; 415 frames, 78% at 60 fps, 0% under 30) | 18.0 / 30.0 (99th 30.5, worst 30.8; ~567 frames, 40% at 60 fps, 0% under 30) |
| Baseline again, 2026-10-14 (0.12.0) | 9.7 / 22.5 (worst 28.6; 415 frames) | 18.0 / 29.8 (worst 30.6; 566 frames) |
| **LVGL style cache (current)**, 2026-10-14 ([§4.10](04-display-rendering.md)) | 9.5 / 21.8 (worst 27.6; 415 frames) | 17.1 / 27.0 (worst 27.4; 565 frames) |

- **Draw-bound.** Bus is 1.0–1.2 ms a frame in both bundles and rotate 0.0 (every scene but *Rotate* runs at 0°, and Rotate's transpose is Core 0's): drawing on Core 1 is the frame. The bus wait that remains is a band that drew faster than the previous one was sent (a full band is ~1.5 ms at 55 MHz, and its buffer is held for the whole transfer at 0°) plus the previous frame's tail; releasing bands at once with a copy on Core 0 could take at most that ~1 ms, so it is not worth doing yet.
- **Per scene**, Normal (avg / 95th / worst): Volume 1.5 / 1.8 / 1.9, Mute 11.8 / 14.7 / 14.7, Settings panel 14.4 / 22.8 / 23.5, Brightness 8.1 / 22.5 / 24.3, Language 13.0 / 22.8 / 23.5, Info 13.4 / 22.8 / 28.9, Rotate 13.6 / 22.8 / 23.5. Every scene that opens the panel shares the ~22.8 / 23.5 tail: the panel sliding over the whole screen. Dev: Dev Tools 15.0 / 27.0 / 28.5, LINK 17.4 / 25.3 / 28.4, INPUT 18.4 / 26.3 / 28.4, DRAW 21.5 / 30.5 / 30.8, SYSTEM 18.4 / 26.0 / 28.4, Dev controls 13.3 / 24.8 / 28.4 — dense label cards, drawing cost.

**The first suite** (2026-09-28 to 2026-10-11, retired): six fixed scenarios that moved the discs directly rather than through touch — panel slide over the live main screen (59 frames, ~120k px each), the same at 90°, page slide over the main screen (59, ~113k), arc sweep 0→100→0 (99, ~4k), full redraw (30, ~217k), page over the open panel. It was retired because the firmware no longer drew what it measured: pages hide the panel and slide over black, the panel covers the main screen, rotation moved to Core 0, and the developer pages had no scenario. Its results stay below as the record of what each change bought; they are not comparable with the second suite.

**First-suite results** (average ms per frame; Dev-Release, Service connected, 2026-09-28):

| Step | Panel slide | Panel 90° | Page slide | Arc | Full redraw | Page over panel |
|---|---|---|---|---|---|---|
| Baseline, 150 MHz, LVGL in flash | 49.7 | 59.2 (rotate 8.2) | 87.5 | 8.1 | 94.7 | 90.6 |
| Draw loops in SRAM | 32.2 | 41.0 | 45.8 | 3.3 | 43.9 | 54.0 |
| **All of LVGL in SRAM** | 21.3 | 29.6 (rotate 7.5) | 31.9 | 2.5 | 30.9 | 36.8 |
| + 200 MHz, 1.15 V, bus 50 MHz | 16.8 | 26.3 (bus 4.4) | 26.7 | 2.1 | 24.6 | 30.4 |
| + 220 MHz (current clock, every build), bus 55 MHz | 15.2 | 24.0 (bus 4.0) | 24.3 | 1.9 | 22.4 | 27.7 |
| + one transfer per rotated band | | 20.0 (bus 0.7) | | | | |
| **+ 2×2 block transpose (current)** | 15.2 | **17.1** (rotate 2.0) | 24.3 | 1.9 | 22.4 | 27.7 |

**The two page scenarios slide the Info page**, which carried the five chip-diagnostics cards in Dev builds until 2026-10-11. Those moved to the developer tools ([§4.9](04-display-rendering.md)), so the Info page is now lighter and *Page slide* and *Page over panel* runs from that date measure less drawing than the table above: compare them only with each other.

What the numbers established:
- **The bus is never the limit at 0°** (≤0.6 ms a frame at 150 MHz); drawing on Core 1 is. Drawing ran at ~0.5 µs per pixel at baseline.
- **Drawing scales with the clock** (−25% for 150 → 200 MHz on the panel slide, arc, redraw); the two text-heavy page scenarios gained less (−17%), plausibly because font data is still read from flash, whose clock the boot ROM fixes — not measured.
- **Rotation** cost ~8 ms a frame because the first transpose went through 4 KB buffers in chunks, each waiting on the previous transfer; at higher clocks the bus wait showed (4.4 ms). Band-sized buffers (2 × 26 KB) sent each rotated band as one transfer, overlapped with drawing again; a 2×2 block transpose with 32-bit accesses cut the transpose 61%, to ~2 ms a frame. Since 2026-10-11 the transpose runs on Core 0 with the rest of the delivery ([§4.10](04-display-rendering.md)), so it costs Core 1 nothing; the benchmark's split now reads *bus* as Core 1's wait for a free buffer and *rotate* as Core 0's transpose, in parallel.
- **Temperature**: idle die ~36 °C at 150 MHz (≈13 °C over a 23 °C room), the benchmark adds only ~2 °C; 200 MHz at 1.15 V adds ~2 °C idle (the voltage step, not the clock); 220 MHz peaks 40.4 °C. Heat is dominated by the Pod being on (panel included), not rendering.
- **Dropped**: snapshotting the settings panel into an image (`lv_snapshot`) — a full-screen disc is 434 KB as RGB565, ~650 KB with alpha, against ~117 KB free. Replaced by a design change: a page hides the panel while open ([§4.11](04-display-rendering.md)).
- **Still untried**: LVGL 9's faster renderer (most expensive, last; [§4.4](04-display-rendering.md)). An ESP32-S3 port was discussed (same partial rendering, estimated 1.5–2.5× faster rasterisation, no guaranteed steady frame rate); an ESP32-P4 is out (only large non-OLED round panels).

**Frames in normal use** (dev builds): the benchmark scripts its touch and forces its frames, so what touch costs real gestures is measured by the developer tools' two frame cards ([§4.9](04-display-rendering.md)) — every refresh, split by finger down or up, average and 95th/99th percentile, and the touch interrupts' share. Rows are recorded the same way as the benchmark's: one change at a time, Dev-Release, Service connected.

| Build (2026-10-11) | Scene | Finger down: avg / 95th / 99th | Touch per frame | Touch share |
|---|---|---|---|---|
| Blocking read, sampled per band | dev-tools list, continuous drag | 61.4 / 73 / 75 ms | 5.75 ms | 9.3% |
| Asynchronous read ([§5.1](05-touch-interaction.md)) | the same | 53.9 / 66 / 67 ms | < 0.01 ms | 0.0% |

What these established: **pages are expensive to draw on their own** — the Info page takes ~39 ms to render opening, at rest, against the main screen's 22 ms full redraw — and touch was about a tenth of a page frame with a finger down. *Finger up* is not quoted against it: it mixes idle repaints with momentum scrolling, which draws as much as a drag (its 99th was 64 ms, worst 69). Where a page frame's drawing goes is measured by the draw profile below.

**The draw profile** (dev builds, the developer tools' DRAW page, [§4.9](04-display-rendering.md)): per finger class and frame range, the time per kind of drawing — LVGL's draw calls wrapped with ld `--wrap`, style lookups timed with the DWT cycle counter, *Other* the rest of the frame — with object draws and style lookups counted. The wrappers cost ~3 ms a frame, so Release frames are lower. Same scene throughout: dev-tools list drag, finger down, frames between 22 and 40 ms (one scrolling frame each), 2026-10-11:

| Step | Frame | Rounded | Style | Other | Glyphs | Object draws | Lookups |
|---|---|---|---|---|---|---|---|
| Baseline (0.9.0), 0° | 65.6 (slow range) | 33.3 | — | 21.8 | 6.4 | — | — |
| Square disc; ring mask drawn by hand, only while sliding | 32.4 | 1.4 | — | 20.3 | 5.3 | — | — |
| (split: `style` and `layout` timed apart) | 35.1 | 1.2 | 8.7 | 11.4 | 6.4 | 345 | 9365 |
| Panel delivery on Core 0, at 90° | 36.1 | 1.0 | 10.0 | 12.1 | 5.8 | 371 | 10.6k |
| 44-line bands, 90° | 30.5 | 0.9 | 7.9 | 9.2 | 5.8 | 266 | 8283 |
| Baseline again, 2026-10-14 (0.12.0, LINK page list), 90° | 23.8 | — | 5.0 | 6.6 | — | 212 | 5263 |
| **LVGL style cache (current)**, 90° | **22.9** | — | 3.8 | 6.7 | — | 214 | 5321 |

What it established:
- **Rounded rectangles were half the frame**: every disc was a full-screen circle, with a 666 px ring border to hide its corners, redrawn in every band. A disc is now square — the glass rounds it at rest — and a hand-drawn ring mask (one fill per side per row, anti-aliased edge) shows only while it slides.
- **Layout is not the cost** (0.4 ms): scrolling by setting the column's `y` does not relayout. What remains is per object per band: ~27 style lookups at ~0.9 µs each (LVGL 8.4 has no style cache; inherited text props walk the parent chain) and ~6 draw events — about 58 µs per object draw. The levers are fewer object draws (taller bands, fewer objects on screen) or cheaper ones.
- **Objects off screen cost almost nothing**: LVGL skips an object outside the band after one rectangle test (`lv_obj_redraw`, `refr_obj`), without lookups or events. Building only the visible part of a long list would save heap, not frame time.
- **Images, layers, the ring mask, layout and Core 1's wait for delivery each stayed under 1 ms**; the DRAW page shows them as one *Minor* row.
- **What the style lookups are spent on** (2026-10-14, a temporary probe in the lookup wrapper, never committed; run at 150 MHz by mistake, so its times are not comparable, its shares are): per lookup 1.5 levels and 2.0 styles scanned, **87% answered by the property's default**. The ten most read properties (border width, paddings, clip corner, border post, width, radius, transform width; ~71% of lookups) are all non-inherited, read by LVGL itself per object and per band in `lv_obj_draw`. Neither the theme nor the inherited walk is the cost, and no change to our styles removes them. Fewer objects and taller bands were exhausted (user), and LVGL 9 was set aside for this alone, so its style cache was backported ([§4.10](04-display-rendering.md)).
- **The style cache bought** −1.2 ms of style (−24%) and −0.9 ms of frame on the drag, and −2.8 ms on the Dev bundle's 95th. *Lookups* stays the same because the wrapper counts them before the shortcut. The ~3.8 ms left includes the wrapper's own fixed cost per lookup, which Release does not have. Visual pass over every screen and rotation: clean.
- **Open options**, not yet measured: fewer objects per visible page; setting inherited text properties on labels themselves; LVGL 9's parallel draw units (the big lever, the port of §4.4).
- **Held, on purpose** (user, 2026-10-11): RAM is kept for future development, so nothing more goes into SRAM for frame rate. **52-line bands** (+23 KB) are out. **Font data in SRAM** is parked until there is a reason: the two text fonts are ~46 KB in full (`auris_text_24` 21.2 KB of bitmaps, `auris_text_18` 12.8 KB, plus ~12 KB of glyph metrics and kerning between them), against ~6 ms of glyphs per scrolling frame whose share spent waiting on flash is unmeasured; measure with everything moved before choosing what to keep. **240–250 MHz** is not pursued: at most ~13% for less margin on every Pod in the field, on a chip rated for 150 MHz, and a soak first ([§7.2](07-toolchain-build.md)).

**Chip temperature** (dev builds, `src/temp_monitor.c`). Core 0 owns the ADC: free-running on the on-die sensor from boot, one sample a second (an average of 32 conversions), keeping a 5-minute average (running sum) and peak (monotonic queue) and the peak since boot, published to Core 1 through a seqlock mailbox. The benchmark reads its own average of 8 conversions per frame, outside the timed part, from the result register (either core may read it without touching the ADC's configuration). Uncalibrated: expect a fixed per-unit offset of a few °C — compare runs, not absolutes.

**Chip diagnostics** (dev builds): cards on the developer tools' SYSTEM and LINK pages ([§4.9](04-display-rendering.md)) — on the Info page until 2026-10-11 — read once a second and **only while the page is open** — *Processor* (CPU clock measured by the frequency counter, core voltage as the regulator setting, uptime, last reset), *Clocks* (USB measured; flash = clk_sys over the boot ROM's divider, 3 → 73.3 MHz at 220; display bus), *Memory* (LVGL heap use and fragmentation, Core 1's stack peak, [§3.4](03-multicore.md)), *Chip temperature*, *USB bus* (last bus event and how long ago; counts of mounts, unmounts, suspends, resumes, [§2.7](02-usb-transport.md)). Readings are `src/chip_info.c`. A measured clock more than 1% off its setting, and a reset by our own watchdog, show amber. Two traps found on hardware: **the refresh timer must be deleted with the diagnostics section itself**, not with one of its cards (on 2026-10-01 adding a card detached it, the timer outlived the page, wrote into freed labels and rebooted the Pod); and **the last-reset cause must be captured first thing in `main()`**, because `watchdog_enable` writes the marker the SDK uses to tell our watchdog from the boot ROM's restarts (which also go through the watchdog after every `.uf2` copy) — read later, every run looked like a watchdog reset.

**For hot-path measurement** use the Cortex-M33's DWT cycle counter rather than guessing from code. Logging without disrupting timing is UART or RTT through a probe, never `printf` over USB CDC — the real descriptor set has no CDC interface ([§2](02-usb-transport.md), [§7.2](07-toolchain-build.md)).
