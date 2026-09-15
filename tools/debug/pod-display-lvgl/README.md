# pod-display-lvgl

Second brick after `pod-display-bringup` (P0), per `docs/clipboard/pod-firmware-brainstorm.md`
("Where the next session picks up" / "Concrete next actions"). A near-verbatim port of
WaveShare's own LVGL porting layer and baseline demo — `examples/lvgl/lv_port/` +
`examples/lvgl/lvgl_example/` in `auris-demo-materials`
(`WaveShare Resources/RP2350-Touch-AMOLED-1.43-Demo-V2.0/C/`) — built standalone against a
vendored copy of `libraries/bsp` and a trimmed vendored copy of `libraries/lvgl`.

Deliberately jumps ahead of the brainstorm's original ordering (multicore split was slated as
the "foundation" brick) because the banded partial-buffer pipeline and the TE/tearing question
it interacts with (`docs/clipboard/pod-display-rendering.md`, "Frame cadence") are genuinely
novel, untested-on-hardware design with no vendor precedent for the *sizing*, even though the
mechanism itself is the vendor's own. Isolating that one variable before adding multicore's own
untested IPC design avoids the "too many new variables at once" failure mode P0 was created to
avoid in the first place.

## What this proves

Whether the vendor's own partial-buffer, double-buffered LVGL porting layer — the pattern
`pod-display-rendering.md` recommends Auris Pod build on rather than a full-framebuffer
approach — actually renders correctly on this physical board, single-core, with nothing
Auris-specific layered on top yet. Concretely: `lv_port_disp_init(466, 466, 0, false)` (the
`false` is `enabled_direct_mode` — partial-render mode, matching the ecosystem doc's
recommendation, not the single-full-screen-buffer alternative), two `width*height*2/8` ≈ 54.3 KB
buffers, LVGL's built-in `lv_demo_widgets()` screen (buttons, sliders, arcs, tabs — enough
varied redraw/animation traffic to exercise the banded pipeline more than a static screen
would), and touch input wired through the vendor's own FT6146 port (`lv_port_indev.c`) so the
demo is actually interactive on hardware, not just animating on its own.

This is also the practical way to finally get evidence on the TE/tearing question
`pod-display-rendering.md` flagged as unresolved (vendor firmware enables the panel's TE output
at init but never reads it) — see "What to observe" below.

## What was left out of the vendored LVGL copy, and why

The vendor's `libraries/lvgl/` is ~96 MB as shipped, almost entirely because
`LV_USE_DEMO_MUSIC` defaults to `1` and its `demos/music/` assets (album art, ~50 MB of C-array
image data) get vendored along with it even though nothing in this brick calls
`lv_demo_music()` — the vendor's own `lvgl_example.c` has that call commented out already. This
brick only needs `lv_demo_widgets()`, so instead of vendoring the whole 96 MB tree verbatim:

- **Kept, untouched**: `src/` (the actual LVGL engine — the thing under test), `examples/`
  (LVGL's own generic API examples — not used by this brick's code, but kept so the library's
  own `env_support/cmake/custom.cmake` glob-and-build logic runs exactly as the vendor wrote it,
  no CMake patching needed), `lvgl.h`, `CMakeLists.txt`, `env_support/cmake/custom.cmake`,
  `lvgl.pc.in` (a tiny pkg-config template `custom.cmake`'s `configure_file()` call requires to
  exist, even though nothing in this brick uses pkg-config), `demos/lv_demos.h`, `demos/widgets/`
  (the one demo module actually used).
- **Dropped**: `demos/music/`, `demos/benchmark/`, `demos/stress/`, `demos/keypad_encoder/`
  (other demo modules, all ~50 MB combined, none called by this brick), `docs/`, `tests/`,
  `scripts/`, `.github/`, packaging metadata (`Kconfig`, `*.mk`, `library.json`, etc.).
- **One deliberate edit to vendor's `lv_conf.h`** (the only content change in the whole vendored
  tree): `LV_USE_DEMO_MUSIC` flipped from the vendor default `1` to `0`, with a comment at the
  change site explaining why — `demos/lv_demos.h` unconditionally `#include`s
  `music/lv_demo_music.h` when that flag is `1`, which would fail to find the header since
  `demos/music/` wasn't vendored. Every other line of `lv_conf.h` (color depth, buffer/memory
  sizing, DPI, assert/log settings) is untouched vendor default.

Net result: ~29 MB vendored instead of ~96 MB, with zero changes to any vendor CMake logic and
exactly one documented, necessary line changed in `lv_conf.h`.

## Status

Scaffolded and built end-to-end (2026-09-15), flashed via BOOTSEL, and run on real hardware
(2026-09-15, same day). Widgets render correctly and touch drives them (tabs, slider, etc. all
respond). **Tearing is real and clearly visible**, not a display-border artifact mistaken for
one — see "Result: tearing confirmed" below. This resolves the open TE/tearing question from
`pod-display-rendering.md` ("Frame cadence") in the direction that question's own evidence
already pointed: the panel enables TEON at init and the reference firmware never reads it, and
now there's a direct on-hardware observation to go with that code-level finding.

## Pass / fail

- **Pass** (rendering/touch): `lv_demo_widgets()`'s screen renders correctly on the round panel
  (tabs, sliders, buttons, arcs all legible, correctly colored, no garbling) and touch correctly
  drives the widgets (tapping a tab switches it, dragging a slider moves it). **Confirmed.**
- **Fail** (tearing): visible tearing during interaction. **Also confirmed** — see below. This
  brick's job was to surface this, not to avoid it (no anti-tearing mechanism is implemented, see
  "Result" below), so this "fail" is an expected, useful outcome, not a defect in the brick.

## Result: tearing confirmed on real hardware (2026-09-15)

Dragging the `lv_demo_widgets()` slider **horizontally**, at only a moderate speed (not
maximum-effort fast), produces clearly visible tearing — unambiguous, not mistakable for a
widget/container border artifact, per direct observation on the physical board. Vertical/mixed
dragging needed a much faster motion before tearing became clear enough to be sure it wasn't a
static UI line; horizontal dragging made it obvious at moderate speed.

**Why this brick doesn't prevent it — confirmed by reading this brick's own vendored
`bsp/bsp_cd5300.c`, not just inferred from the earlier brainstorm doc:**
- `bsp_cd5300.c` line ~103 sends `{.reg = 0x35, .data = {0x00}, ...}` at init — MIPI DCS
  Tearing-Effect-Line-ON (TEON). The panel is told to start emitting a TE sync pulse.
- `flush_dma_done_cb` (`bsp_cd5300.c` line ~57) — the only thing that gates when the next band
  write starts — fires purely off the DMA-complete IRQ (the PIO/QSPI transfer finished), with no
  dependency on any TE signal. No GPIO is read as a TE input anywhere in this brick's `bsp/`.
- So every band write lands in the panel's GRAM the instant its own DMA finishes, completely
  independent of where the panel's internal scan-out currently is. A write landing mid-scan is a
  real tear, and apparently a reproducible one, not a rare edge case, under horizontal-drag-driven
  redraw traffic.

**Why horizontal drag specifically**: plausible explanation, not yet verified — a horizontal
slider drag repeatedly invalidates a full-buffer-width, short-height region at high frequency
(the knob's x-position changes almost every LVGL tick), which likely means more `flush_dma` calls
per second than other interactions in this demo produce, and therefore more chances per second
for a write to collide with an in-progress scan. Worth confirming against real DWT/IRQ timing
before treating as settled, but it's consistent with "more flush frequency → more collision
opportunities" rather than pointing at anything else new.

**This is now the concrete, hardware-verified case for wiring up real TE synchronization** — the
next actionable step per `pod-display-rendering.md`'s own plan is probing **GPIO 18** (the one
unexplained gap in `bsp_co5300.h`'s pin table) for a periodic edge independent of QSPI activity,
to confirm whether it's the physically-routed TE line before writing any GPIO-IRQ-gated flush
logic against it.

## Build

Same toolchain and gotchas as `pod-display-bringup` — see that brick's `README.md` ("Build"
section) rather than repeating them here; nothing about the toolchain setup changes for this
brick. Only the paths and target name differ:

```bat
@echo off
call "<ProgramFiles>\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvarsall.bat" x64
set PATH=<ProgramFiles>\xpack-arm-none-eabi-gcc-15.2.1-1.1\bin;<ProgramFiles>\RaspberryPi\picotool-2.3.1;%PATH%
cmake -G Ninja -S "<repo>\tools\debug\pod-display-lvgl" -B "<repo>\tools\debug\pod-display-lvgl\build"
cmake --build "<repo>\tools\debug\pod-display-lvgl\build"
```

Output: `build/pod_display_lvgl.uf2`.

## Flash

BOOTSEL drag-and-drop only, same as P0 — hold BOOTSEL while plugging in the Pod, drag
`pod_display_lvgl.uf2` onto the mass-storage device that enumerates.

## Notes

- USB is `printf` debug output only (`pico_stdio_usb`), same caveat as P0's README: not the real
  Pod protocol, not viable past `tools/debug/` bricks.
- `bsp/` is vendored fresh for this brick (not shared with `pod-display-bringup`'s copy), per
  that brick's own note that each brick gets its own copy rather than a shared dependency.
- LVGL v8 API used throughout (`lv_disp_drv_t`, `lv_area_t`) — matches the vendor's shipped
  version and the "stay on v8 for v1" lean in `pod-display-rendering.md`; not revisited here.
- IMU, RTC, battery, SD card BSP files are vendored as part of the whole `bsp/` directory (the
  vendor's own `CMakeLists.txt` builds it as one library) but nothing in this brick calls into
  them — same as P0.
