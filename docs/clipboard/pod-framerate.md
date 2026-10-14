# Pod frame-rate optimisation — handoff

Belongs to: pod §6 (execution budget, §6.6 results), pod §4 (rendering, §4.9 dev-tools page, §4.10 LVGL integration, §4.11 pages). Opened 2026-10-11, after firmware 0.9.0 (`pod-v0.9.0-beta.1`).

## Goal

Raise the frame rate in the heaviest scenarios — dragging or scrolling a settings page — without hurting touch fidelity (every report read, real timestamps, kinetic flings, no lost or phantom taps). Measure first, one variable at a time, keep only what the numbers support (pod `CLAUDE.md`, §6).

## Where things stand (2026-10-11, end of session 2)

- **Same dev-tools list drag: 65.6 → 30.5 ms per scrolling frame** (no slow frames left). Done, in this order, results in the log below:
  1. **Draw profiler** (DRAW page) — found rounded rects at 51% of a frame.
  2. **Square disc + hand-drawn ring mask** shown only while a disc slides — rounded 33.3 → ~1 ms.
  3. **Splitting `other`** — not layout (0.4 ms): per-band style lookups (~0.9 µs each, ~27 per object draw) and the per-band tree walk/draw events.
  4. **Panel delivery on Core 0** — rotation, windows, DMA, brightness off Core 1; 90° now costs Core 1 what 0° did. Pod §3.2/§3.3 rewritten (user, 2026-10-11: Core 1 is a whole core *for rendering*; everything else is I/O on Core 0).
  5. **44-line bands, 22-line rotation buffers** — object draws −28%, frame −15%. RAM free after: 98.0 KB Release, 88.7 KB Dev-Release.
- **Profiler overhead** ~3 ms/frame in Dev-Release (wrappers on ~8k style lookups); Release frames are lower than the cards show.

## Open before anything else

- Steps 1–5 are committed (`acf0ad6`) and visually confirmed by the user (2026-10-11: every rotation, brightness, dimming; small tearing accepted).
- Results 1–5 are written into pod §4.9 (DRAW page), §4.10 (bands, delivery), §4.12 (rotation buffers) and §6.6 (draw profile, open options); this file now only tracks the next steps.

## Session 3 (2026-10-11): virtualisation ruled out, dev tools split

- **Rendering only visible objects was considered and set aside**: LVGL 8 already skips an object outside the band after one rectangle test (`lv_refr.c` `lv_obj_redraw`, `refr_obj`), with no style lookups or draw events. The 266 object draws are visible objects times the bands each crosses. A bigger tree costs memory and ~1 µs per skipped sibling per band, not frame time. Levers left: fewer visible objects, taller bands, clock, LVGL 9.
- **Dev tools split into a hub and pages** (pod §4.9): `{ }` opens the Dev Tools hub (panel layout, 2 + 3 + 3: BENCH, LINK, INPUT, DRAW, SYSTEM, START/STOP, FREEZE/LIVE, RESET; Freeze now holds every page through one snapshot); DRAW's negligible kinds share a *Minor* row, *Masked* row dropped. Committed cc18a9, checked on the Pod.
- **Settings layout**: the status stays fixed, rows fade into it through a 24 px dithered strip and a disc-coloured cover below (pod §4.11). Checked on the Pod.

## Session 4 (2026-10-11): benchmark baseline on hardware

- Second suite's first runs found three benchmark faults, fixed (pod §6.6): LVGL's own refresh drew scripted changes unmeasured, frames were paced with idle between them, and each frame waited for its tail on the bus.
- Baseline: Normal 9.8 / 22.5 ms, Dev 18.0 / 30.0, nothing under 30 fps. **Draw-bound**: bus 1.0–1.2 ms a frame, so releasing bands with a copy on Core 0 is not worth it yet.
- **Normal's tail is the panel sliding over the whole screen** (~22.8 / 23.5 ms in every scene that opens it); **Dev pages are 17–21 ms on average**, DRAW the heaviest: dense label cards, drawing cost. Next targets, measured with the DRAW page.

## What is left in a scrolling frame (90°, mid range)

Style ~7.9 ms, other ~9.2, glyphs ~5.8, shapes 2.7, rect 2.1, labels 1.6, rounded 0.9, layout 0.4; Core 0 3.3 in parallel, Core 1 never waits.

## Options to discuss next

Font data in SRAM, 240–250 MHz and 52-line bands are held by the user (2026-10-11, RAM kept for future work); pod §6.6 records why and what font data would cost.

4. **Fewer objects per page** — design, the user's call. Pick the target from the second suite's per-scene results (pod §6.6), not from the older dev-tools-list or Info readings: in Normal every scene is bounded by the panel slide's shared tail, and the dev pages (DRAW heaviest) carry the highest averages.
5. **Cheaper lookups** — measured 2026-10-14 (session 5): the parent walk is short, the cost is LVGL's own unset-property reads; being done as the LVGL style cache patch (*Next* below).
6. **LVGL 9 parallel draw units on Core 0** — the big lever, deferred port (pod §4.4); now in line with the §3.2 principle, still a large change for the user to decide.

## Instruments available

- **DRAW page** (Dev-Release, settings panel → DRAW): per finger class, frames filed slow (>40 ms) / mid / fast (<22.2 ms); rows per kind (rect, rounded, glyphs, labels, image, shapes, layers, ring, layout, style, wait, other), masked, Core 0 delivery µs, object draws, style lookups; tap a card to cycle ms / share / worst frame; Reset clears it and the frame cards. Labels/layout/lookups/object draws come from ld `--wrap` (dev builds only, CMakeLists.txt); style time from the DWT cycle counter.
- **Dev-tools page** frame cards (pod §4.9).
- **Render benchmark** (Dev Tools hub → BENCH, pod §6.6), **frozen**; second suite of scripted user scenarios since 2026-10-11, normal and dev bundles, baseline recorded (draw-bound, bus ~1 ms); its split means bus = Core 1's wait for delivery, rotate = Core 0's transpose (in parallel), draw = frame − bus.
- Flashing without hands: the Pod test bench (`tests/Auris.PodTestBench`, pod §11): stop `AurisService`, `run --name bench`, `ctl bench loader enter`, `loader info`, `loader load <uf2> partition=<the one that did not boot last>`, wait for the handshake, `shutdown`, start the Service again.

## Draw profile results

Instrument: the DRAW page (Dev-Release, settings panel → DRAW): per-kind draw time, frames filed slow (>40 ms) / mid / fast (<22.2 ms), by finger. Its cards cost ~130 objects; on the dev-tools page they ran LVGL's 72 KB heap out (crash on open), hence their own page.

2026-10-11, baseline (0.9.0 + profiler), ms per frame:

| Gesture | Range | Frames | Frame | Rounded | Other | Text | Shapes | Rect | Bus | Masked |
|---|---|---|---|---|---|---|---|---|---|---|
| Dev-tools list drag, finger down | slow | 197 | 65.6 | 33.3 | 21.8 | 6.4 | 2.9 | 1.1 | 0.1 | 0.0 |
| | mid | 22 | 24.6 | 13.9 | 7.9 | 1.3 | 0.2 | 1.0 | 0.3 | 0.3 |
| | fast | 152 | 6.6 | 2.9 | 1.8 | 0.3 | 1.1 | 0.2 | 0.3 | 0.0 |
| Same session, finger up | slow | 135 | 63.3 | 33.5 | 19.9 | 5.8 | 3.0 | 1.1 | 0.1 | 0.0 |
| | mid | 15 | 30.5 | 13.0 | 9.3 | 1.7 | 4.0 | 0.9 | 1.6 | 0.1 |
| | fast | 157 | 8.8 | 4.4 | 2.3 | 0.4 | 1.2 | 0.3 | 0.2 | 0.0 |

Reading: frames are bimodal (full repaints while scrolling vs. small value updates). In a slow frame **rounded rectangles are ~51%** and **`other` ~33%**; text ~10%; images, layers and rotation nothing. Masks from other objects are ~0, so the handoff's "layered masks" theory is out — a rounded rect's cost is its own radius handling. Every scrolling frame redraws, per band, the disc (a full-screen circle background) and the ring mask (a 666 px circle with a 100 px border, there only to hide the square's corners while the disc slides), plus the cards (radius 18).

### Step 1+2: square disc, ring mask only while sliding, ring drawn as a square with a circular hole

The disc lost its radius (the glass rounds it at rest); every disc carries a ring mask shown only while the disc is off its resting place; the mask is drawn straight into the band (one fill per side per row, anti-aliased edge from d²) instead of a 666 px styled border with two rounded edges. Its drawing is not a draw callback, so during slides it lands in `other`.

2026-10-11, same dev-tools list drag (finger down) and a session with page swipes (finger up), ms per frame:

| Card | Range | Frames | Frame | Other | Text | Shapes | Rect | Rounded | Bus |
|---|---|---|---|---|---|---|---|---|---|
| Finger down | slow | 0 | – | | | | | | |
| | mid | 284 | 32.4 | 20.3 | 5.3 | 2.9 | 2.1 | 1.4 | 0.3 |
| | fast | 222 | 14.3 | 7.4 | 1.3 | 1.6 | 1.0 | 2.3 | 0.7 |
| Finger up | slow | 0 | – | | | | | | |
| | mid | 359 | 32.3 | 20.1 | 5.1 | 3.1 | 2.1 | 1.6 | 0.3 |
| | fast | 110 | 7.1 | 4.3 | 0.4 | 0.6 | 0.5 | 0.6 | 0.6 |

Result: **no slow frames left**; a scrolling frame 65.6 → 32.4 ms (about 2×), rounded 33.3 → 1.4 ms. `other` is now ~62% of a scrolling frame and is the next target.

### Splitting `other` (1): labels, ring, counts

Added: `label` (lv_draw_label wrapped with ld `--wrap`, minus the glyphs inside), `ring` (the custom mask, timed), and per-frame counts of object draws (lv_obj_init_draw_rect_dsc) and style lookups (lv_obj_get_style_prop). Dev-tools list drag, finger down, mid range (575 frames): frame 34.1 ms (+1.7 vs. the previous build: the instrumentation itself), other 20.2, glyphs 5.9, shapes 2.7, rect 2.1, **labels 1.7**, rounded 1.1, **ring 0.3**, bus 0.1; **358 object draws, ~10k style lookups per frame**. Labels and ring are not what `other` is. Suspect: the page scrolls by setting the column's `y` style every frame, which in LVGL 8 marks layout dirty — a full flex relayout and style resolution per step. Next build times `layout` (lv_obj_update_layout, wrapped) and `style` (lookups, DWT cycle counter) apart.

### Splitting `other` (2): layout and style

Same drag, finger down, mid range (239 frames; 38 now slow — the added instrumentation pushes ~1 ms more): frame 35.1, **other 11.4, style 8.7**, glyphs 6.4, shapes 2.4, rect 2.1, labels 1.7, rounded 1.2, ring 0.7, **layout 0.4**, bus 0.1; 345 object draws, 9365 lookups.

- **The relayout suspicion was wrong**: layout is 0.4 ms. Scrolling by the column's `y` style is not the cost.
- **Style is ~0.9 µs (~200 cycles) per lookup, ~27 lookups per object draw**: the lookups are the draw events' own (each object re-reads its style for every band it crosses; LVGL 8.4 has no style cache, and inherited text props walk up the parent chain), not layout's.
- **What is left in `other` scales with the same count**: the per-band tree walk and the ~6 draw events sent per object per band.
- So ~20 ms ≈ 345 object draws × ~58 µs. The levers are fewer object draws (taller bands, fewer objects per page) or cheaper ones.

### Step 2: panel delivery on Core 0 (28-line bands unchanged)

Core 1 hands each band to Core 0 (`display/panel_delivery.c`), which rotates, addresses and sends it; pod §3.2 rewritten (Core 1 = a whole core for rendering, the rest is I/O). Drag at **90°**, finger down, mid (400 frames): frame 36.1, other 12.1, style 10.0, glyphs 5.8, shapes 2.8, rect 2.1, labels 1.8, rounded 1.0, layout 0.4, **wait 0.0**, **Core 0 2.8 (in parallel)**; 371 object draws, 10.6k lookups. Every earlier row was at 0°: per object draw 90° now costs what 0° did (~97 vs ~102 µs), so the ~2 ms rotation used to add on Core 1 (§6.6) is gone from it.

### Step 3: 44-line bands, 22-line rotation buffers (two transfers per rotated band, on Core 0)

RAM after: 98.0 KB free (Release), 88.7 KB (Dev-Release). Same drag at 90°, finger down, mid (359 frames): **frame 30.5** (36.1), other 9.2 (12.1), style 7.9 (10.0), glyphs 5.8, shapes 2.7, rect 2.1, labels 1.6, rounded 0.9, layout 0.4, wait 0.0, Core 0 3.3 (in parallel); **266 object draws (371, −28%), 8283 lookups (10.6k, −22%)**. Frame −15%, all of it from the per-band work; drawing kinds unchanged.

## Session 5 (2026-10-14): what the style lookups are spent on

Measured with a temporary probe in the dev-build wrapper of `lv_obj_get_style_prop` (`src/ui/lv_port.c`): each lookup walked again to count levels, styles and default fallbacks, plus a per-property histogram on the DRAW page. **The probe was removed afterwards, never committed**, so every comparison is made on the committed profiler alone. Dev-tools list drag at 90°, finger down, mid: frame 34.4, style 7.1, other 9.9; 211 object draws, 5151 lookups (~1.4 µs each, ~24 per object draw).

- **Per lookup: 1.5 levels, 2.0 styles scanned, 0.5 of them shared (theme or `lv_obj_add_style`), 87% answered by the property's default.** So neither the default theme (dropping it was planned and abandoned) nor the inherited walk is the cost: it is the number of lookups, each paying a fixed price mostly to learn a property is unset.
- **By property** (per frame / share answered by the default): border_width 740 / 96%, pad_left 480 / 99%, pad_right 474 / 100%, clip_corner 398 / 100%, border_post 387 / 92%, width 248 / 49%, pad_top 247 / 90%, pad_bottom 241 / 90%, radius 230 / 82%, transform_width 220 / 100% — ~71% of all lookups. All non-inherited, all LVGL's own per-object, per-band reads in `lib/lvgl/src/core/lv_obj.c` `lv_obj_draw` (cover check, main and post draw, content area and scrollbar geometry). No change to our styles removes them.
- **Fewer objects and taller bands are exhausted** (user, 2026-10-14). LVGL 9 was weighed and set aside for this: its style cache (`LV_OBJ_STYLE_CACHE`, 9.1+, to be confirmed against its sources if ever needed) is the same fix, but the port touches every UI file and the profiler, and does not reduce *other*.

## Next: style cache patch in LVGL 8.4 (decided 2026-10-14) — handover

**Decided (user, 2026-10-14):** backport LVGL 9's style cache idea into the vendored LVGL 8.4 (`src/Auris.Pod/lib/lvgl`, a plain copy with no local changes until now). The first local change to LVGL, agreed as a new approach (root §10.2): no further sign-off for the patch itself, only for anything beyond it.

### Order of work

1. **Baseline on HEAD first**: the §6.6 baseline row is from 2026-10-11 and later commits may have moved it. Build the Dev-Release, flash (below), then on the Pod: (a) BENCH → Start: Normal and Dev avg / 95th / worst / frames; (b) the reference drag: rotate 90°, hub → RESET, drag the LINK page list ~10 s finger down, hub → FREEZE, DRAW page, finger-down card, Mid column: Frame, Style, Other, Objects, Lookups. The user does the physical steps and reads the figures.
2. **Implement the patch** (below); build with 0 warnings.
3. **The same two measurements**, then a visual pass with the user over every screen (main screen, panel, each settings page, all four rotations, the dev pages). A stale cache shows as a missing border, wrong padding or a wrong size, not as a crash.
4. **Keep it only if** the drag frame drops clearly (rough expectation 3–5 ms of ~34 in Dev-Release, less in Release, which has no wrapper) and nothing on screen changed; otherwise revert and record the result.
5. **Document** (below), add the §6.6 rows, update this file. Commit only on the user's instruction (`perf(pod): …`, with a one-line entry in `src/Auris.Pod/CHANGELOG.md` if scrolling got visibly smoother).

### The patch

- **State per object: two 32-bit masks**, `style_main_prop_is_set` and `style_other_prop_is_set`, in `lv_obj_t` (`lib/lvgl/src/core/lv_obj.h`, beside `styles` / `style_cnt`). Bit `prop & 0x1F` is set when any attached style (local, transition, theme or added; any state) holds that property for `LV_PART_MAIN`, respectively for any other part. Hashed into 32 bits as LVGL 9 does: a collision only costs a normal lookup, never a wrong answer. +8 bytes per object.
- **Rebuild, never update incrementally**: one static `refresh_prop_is_set(obj)` in `lib/lvgl/src/core/lv_obj_style.c` clears both masks and ORs in every property of every style in `obj->styles`. A style keeps its properties in `prop1` + `v_p.value1`, `v_p.values_and_props`, or `v_p.const_props`; enumerate them by following `lv_style_get_prop`'s own branches (`misc/lv_style.h`). Custom properties go through the same hash after `LV_STYLE_PROP_ID_MASK`.
- **Call it wherever `obj->styles`, or a style attached to the object, changes** (all in `lv_obj_style.c`): `lv_obj_add_style`, `lv_obj_remove_style`, `lv_obj_set_local_style_prop` and `…_meta`, `lv_obj_remove_local_style_prop`, `get_trans_style` and `_lv_obj_style_create_transition` (a transition style is created and given a value), `trans_del`, and `lv_obj_refresh_style`, which `lv_obj_report_style_change` reaches for a shared style edited after it was attached. **In `lv_obj_refresh_style`, rebuild before its `if(!style_refr) return;`**, or a refresh disabled through `lv_obj_enable_style_refresh(false)` leaves the masks stale. Zero the masks when an object is created and when its styles are all freed (follow `lv_obj_constructor` / `lv_obj_class_create_obj` and `_lv_obj_destruct`).
- **The shortcut**, at the top of `lv_obj_get_style_prop`: when the property is **not** inheritable (`LV_STYLE_PROP_INHERIT`) and its bit is clear in the asked part's mask, skip the search and fall into the existing not-found tail — **not** straight to `lv_style_prop_get_default`: that tail also gives `WIDTH` / `HEIGHT` their class default (`width_def` / `height_def`), and width is a top-ten lookup. Inherited properties keep the normal path.
- **Check our code for the one stale-cache trap**: a shared `lv_style_t` changed with `lv_style_set_*` after it was added to objects, without `lv_obj_report_style_change` (LVGL 8 silently tolerated it). Today `lv_obj_add_style` is used only in `src/ui/settings_panel.c` (3 calls); confirm those styles are never changed afterwards, or add the report call.
- **Mark every changed block** `/* AURIS PATCH: style cache - docs/pod/04-display-rendering.md §4.10 */` so `grep -rn "AURIS PATCH" src/Auris.Pod/lib/lvgl` lists them all.
- **Reading the profiler**: the committed wrapper `__wrap_lv_obj_get_style_prop` sits outside the shortcut, so *Lookups* stays the same and *Style* drops. That is the expected reading.

### Documenting it in the repo (part of the change)

- **Pod §4.10** (`docs/pod/04-display-rendering.md`): a new paragraph, *Local patches to LVGL*: what the style cache does and why (one line of the numbers above, citing §6.6), the files and functions it touches, the `AURIS PATCH` marker, the stale-cache symptom, and the rule: **re-apply on an LVGL 8.x update; drop it on a port to LVGL 9** and use that version's own style cache instead.
- **Pod §4.4** (LVGL v8 for v1): one line that the vendored copy carries local patches, pointing to §4.10.
- **Pod §6.6**: the baseline and patched rows, with the session-5 finding (LVGL's fixed per-object, per-band reads, 87% misses) as the reason.
- **`src/Auris.Pod/CLAUDE.md` rules**: one bullet: `lib/lvgl` carries local patches marked `AURIS PATCH` and listed in §4.10; never replace it with an upstream copy without re-applying them.
- When this topic closes, move this file's outcome into §6.6 and delete the file (ask first).

### Build and flash

- `src/Auris.Pod/build-devrel/` had been configured with `POD_DEV_TOOLS=OFF`, a plain Release; it was reconfigured with `-DPOD_DEV_TOOLS=ON` on 2026-10-14. **After flashing, check that Service's `list-pods` reports `build-type: dev-release`**, or the figures are not from the profiler build.
- Flash with the Pod test bench (*Instruments available* above): no BOOT button needed. If that is unavailable, the installed Service is a normal Release (no `enter-loader`) and picotool cannot reach the running Pod, so the user puts the Pod in BOOTSEL and the `.uf2` is copied onto the `RP2350` drive.

## Rules to keep

- The average is the first figure; the worst frame alone never picks a target (pod §6.6).
- Dev-Release for every measurement (`build-devrel/` or a separate `-DPOD_PERF_MONITOR=ON` folder), Service connected, one change per row in pod §6.6.
- No `lv_*` outside Core 1; display-facing `lv_*` only in `src/ui/lv_port.c`.
- Instrumentation is dev-build only (`POD_DEV_TOOLS`), recorded/paused/reset with the rest of the dev-tools page.
- Rendering is not ported to Virtual Pod; logic changes in the ported files are (pod `CLAUDE.md`).
- A new library, pattern or architectural approach (e.g. LVGL 9, drawing on Core 0) is flagged and agreed first.
- Results go into pod §6.6 as they land; when the topic closes, this file's outcome moves there and the file is deleted (ask first).
