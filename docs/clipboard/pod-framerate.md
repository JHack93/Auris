# Pod frame-rate optimisation — handoff

Belongs to: pod §6 (execution budget, §6.6 results), pod §4 (rendering, §4.9 dev-tools page, §4.10 LVGL integration, §4.11 pages). Opened 2026-10-11, after firmware 0.9.0 (`pod-v0.9.0-beta.1`).

## Goal

Raise the frame rate in the heaviest scenarios — dragging or scrolling a settings page — without hurting touch fidelity (every report read, real timestamps, kinetic flings, no lost or phantom taps). Measure first, one variable at a time, keep only what the numbers support (pod `CLAUDE.md`, §6).

## Where things stand

- **Touch is done.** The read is asynchronous since 0.9.0 (pod §5.1): touch now costs Core 1 under 0.01 ms per frame. Dragging the dev-tools list: 61.4 → 53.9 ms average, 95th 73 → 66, 99th 75 → 67 (pod §6.6 table). Moving touch to Core 0 was rejected (pod §3.2). The I2C clock stays at 100 kHz (pod §5.1: out of spec at 400 with the board's pull-ups, and no frame-time gain left).
- **Rendering is now ~100% of a heavy frame**, and pages are expensive on their own: the Info page takes ~39 ms to render opening, at rest; a dev-tools list drag ~54 ms per frame. The benchmark's 22 ms "full redraw" is the *main screen*, which is cheap — not a baseline for pages.
- **Nothing yet says where a page frame's drawing time goes.** That is the first job.

## Instruments available

- **Dev-tools page** (Dev-Release, pod §4.9): *Frames, finger down / finger up* cards — every refresh in normal use, average, 95th, 99th, worst (1 ms bins), touch share; Reset/Stop/Freeze. *Finger up* mixes idle repaints with momentum scrolling, so compare finger-down to finger-down.
- **Render benchmark** (Settings → BENCH, pod §6.6): six forced scenarios with draw/bus/rotate split. **Frozen** — scenarios change only on the user's explicit request. Its page scenarios measure the Info page *sliding*; no scenario measures a page drawing in place or scrolling its list.
- **Perf overlay** (`-DPOD_PERF_MONITOR=ON`, any build folder other than the release one): F/R/A twice a second. Never in a published image — the release script never passes it.
- Flashing without hands: the Pod test bench (`tests/Auris.PodTestBench`, pod §11): stop `AurisService`, `run --name bench`, `ctl bench loader enter`, `loader info`, `loader load <uf2> partition=<the one that did not boot last>`, wait for the handshake (it confirms the TBYB image), `shutdown`, start the Service again.

## Plan, in order

1. **Profile a page frame** (dev builds only). Split drawing time by kind: rectangles (with and without radius), masks (the pages' ring mask, rounded corners), text (glyph lookup and blending), images/icons, and LVGL's per-band overhead (object-tree walk, style resolution). LVGL 8.4's draw layer (`lv_draw_ctx_t` callbacks: `draw_rect`, `draw_letter`, `draw_img_decoded`, `draw_arc`, …, and `lv_draw_mask_*`) is where wrappers can time each kind. Show it like the frame cards, on the dev-tools page or the benchmark summary — ask before adding a benchmark scenario (frozen). Measure on Info (at rest and opening) and on a dev-tools list drag.
2. **Then the cheap candidates, one at a time**, judged with the frame cards on the same gesture:
   - **Font glyph data in SRAM.** LVGL code is already in SRAM, font data is not (pod §6.1); text-heavy scenarios gained least from clock increases (§6.6), pointing at flash reads. Costs RAM equal to the fonts' size (~117 KB free).
   - **Taller draw bands** (28 → 56 lines, pod §4.10): LVGL walks the object tree once per band, 17 bands a full frame. +51 KB RAM. Keep the height even (2-pixel addressing, §4.3) and both buffers (flush waits at entry, §4.10).
   - **Clock 220 → 240–250 MHz at 1.20 V** (pod §7.2 names it as the next step). Frames scaled near-linearly with clock before. Needs a temperature and stability soak.
3. **Depending on the profile**: masks/radius dominating → a design change (square cards inside a page, one round clip instead of layered masks), discussed with the user since pages' look is theirs; invalidation → keep static parts (status band, scrollbar track) out of the scrolling container.
4. **The big lever, last**: LVGL 9's parallel draw units would let the idle Core 0 rasterise half of each frame (up to ~2× on heavy frames). Needs the LVGL 9 port pod §4.4 defers; it touches `lv_port.c` and every widget, and would put LVGL work on Core 0, against pod §3.2's split — a decision for the user, with pros and cons.

## Rules to keep

- Dev-Release for every measurement (`build-devrel/` or a separate `-DPOD_PERF_MONITOR=ON` folder), Service connected, one change per row in pod §6.6.
- No `lv_*` outside Core 1; display-facing `lv_*` only in `src/ui/lv_port.c`.
- Instrumentation is dev-build only (`POD_DEV_TOOLS`), recorded/paused/reset with the rest of the dev-tools page.
- Rendering is not ported to Virtual Pod; logic changes in the ported files are (pod `CLAUDE.md`).
- A new library, pattern or architectural approach (e.g. LVGL 9, drawing on Core 0) is flagged and agreed first.
- Results go into pod §6.6 as they land; when the topic closes, this file's outcome moves there and the file is deleted (ask first).
