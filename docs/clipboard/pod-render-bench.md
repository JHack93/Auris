# Render benchmark, second suite — first hardware run

Belongs to: pod §6.6 (the benchmark and its results), pod §4.11 (the carousel page). Opened 2026-10-11. Code on branch `claude/vigilant-archimedes-smy2rb` (commit `1ecbe11`, draft PR JHack93/Auris#3); written in a cloud session with no SDK or board, so **never built for the RP2350 nor run**. Checked only with a host `gcc -fsyntax-only -Wall -Wextra` against stub SDK headers, dev and release variants, clean.

## What changed (so the run can be judged)

- `lv_conf.h`: LVGL's tick is now `lv_port_tick_ms()` (the SDK clock, or the benchmark's during a run).
- `lv_port.c/.h`: `lv_port_bench_begin/touch/advance/clock_caught_up/end` — benchmark clock (16 ms a frame), refresh and input timers paused, scripted finger in logical coordinates, real touch samples dropped.
- `render_bench.c/.h`: the script engine and the 13 scenarios (7 normal, 6 dev), bundle histograms, per-scene KPIs, `completed` flag. Paced on real time, settings fixed per scene and restored at the end.
- `main_screen.c/.h`: hold is now *controllable* with fixed name/alias, `emit()` drops everything while held; `main_screen_bench_reset`, `main_screen_bench_arc_point`.
- `settings_panel.c/.h/_parts.h`: bench targets (`settings_panel_bench_point`), page scroll query, reset/closed; no commit while a run lasts; carousel pager (`settings_page_pager_set`), `settings_page_scroll_bind`; summary Close → Dev Tools hub over the open panel. The old page-over-panel path (`page_open_ex`) is gone.
- `dev_tools.c/.h`: the summary carousel (Close · Run · Normal · Normal scenes · Dev · Dev scenes · Close), `DEV_TOOLS_BENCH_CLOSE`.

## Checklist

1. `git fetch origin claude/vigilant-archimedes-smy2rb` and check it out (or merge it into `main` first if `main` moved).
2. **Build Dev-Release** (`build-devrel/`, pod §7) and **Release** — the Release build must compile with every bench path compiled out. Fix any error at its cause; likely spots are the files above (the host check used stub SDK headers, so SDK-side types were not verified).
3. Flash the Dev-Release (pod §11 test bench, or by hand), Service connected.
4. Dev Tools hub → BENCH → Start. Expect roughly a minute or more: frames are paced to at most 60 Hz real time.
5. While it runs, check:
   - [ ] Service sees **no** volume or mute change (Nexus or the Service log): `emit()` must drop everything.
   - [ ] No settings commit / flash write happens during the run.
   - [ ] Touching the panel changes nothing.
6. On the summary:
   - [ ] Opens on *Run*; swipe left and right through every page; a swipe never goes past *Close* at either end, and never closes the summary.
   - [ ] Each page that is taller than the screen scrolls on its own, with the rim scrollbar; the dots follow the page.
   - [ ] Close returns to the Dev Tools hub; swipe hub → panel, panel up → main screen, all normal.
   - [ ] No scene is marked *(stopped)*, and neither bundle says "did not finish".
7. After the run: brightness, idle level, timeout, orientation and language are the user's again; the main screen shows the real state (name, alias, glyph, volume, mute) within a tick.
8. Run it a second time on the same build: **frame counts per scene must match exactly** (that is the determinism claim); times may differ a little.
9. Optional: rotate the Pod to 90° before starting — results must not change (every scene runs at 0° except *Rotate*).

## If a scene stops, or a count differs

- *(stopped)* means a target was not on screen when the script asked for it (`resolve` in `render_bench.c`), or the scene did not end with every page and the panel closed. Watch that scene on the panel during a run to see where it stalls.
- The guesses most likely to need tuning, all in `render_bench.c`:
  - `OPEN_PANEL` (press 233,150 → 233,450 in 14 frames) must start inside the mute area and open the panel.
  - `CLOSE_PANEL` (233,330 → 233,30 in 10 frames) must close it with the list at its end.
  - `SWIPE_AWAY` (420,233 → 120,233 in 8 frames) must start clear of sliders and entries on every page.
  - Scroll strokes start at y 383 / 83 (`stroke_begin`), 300 px; a flick coasts back to the end it came from.
- Gestures were checked on paper against today's tunables (`move_cancel_px` 40, `slide_fling_px_s` 300, `scroll_fling_min_px_s` 300, `scroll_decel_px_s2` 1500, `arc_change_rate` 3600): taps never cross the threshold, swipes and the pull exceed the fling speed, held strokes stop longer than the 150 ms speed window so they do not coast.
- Differing frame counts between two runs mean something still reads the real clock during a run: look for `to_ms_since_boot`/`time_us_*` in UI code that drives what is drawn (the dev pages' "ago" texts change text, not layout, which is expected), and for timers or animations started outside `lv_port_bench_advance`.

## When it works

- Record the first row of **Results, second suite** in pod §6.6 (Normal and Dev: average / 95th, plus anything notable), Dev-Release, Service connected.
- Fold any tuning or finding into §6.6 or §4.11, update the instruments line in `docs/clipboard/pod-framerate.md` if needed, then ask the user before deleting this file.
- No changelog entry: the benchmark is dev-only.
