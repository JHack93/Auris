# pod-display-bringup

**P0** from `docs/clipboard/pod-firmware-brainstorm.md` ("Where the next
session picks up"). Not an Auris-specific test — a near-verbatim port of
WaveShare's own `amoled_flush_rgb` example
(`auris-demo-materials`, `WaveShare Resources/RP2350-Touch-AMOLED-1.43-Demo-V2.0/C/examples/amoled/amoled_flush_rgb/amoled_flush_rgb.c`),
built standalone against a vendored copy of their `bsp` library
(`bsp/`, copied verbatim from `libraries/bsp/` in that same repo).

## What this proves

Whether the vendor's own known-working display path (raw framebuffer, no
LVGL, no multicore, no custom buffer sizing, nothing Auris-specific) works
on this physical board/wiring at all — before any Auris-specific design
(from `pod-multicore-interop.md`, `pod-display-rendering.md`, etc.) gets
built on top of it. A previous firmware attempt introduced everything at
once and got a black screen with no way to isolate the cause; this brick
exists to isolate that one variable first.

## Result

**PASS (2026-09-15), on real hardware.** Panel cycles red → green → blue,
full-screen, once per second, with brightness ramping 0→95 and snapping
back to 0 (a sawtooth by the vendor code's own design, not a bug — see
`amoled_flush_rgb.c`). No black screen, no garbling. This is the P0
result referenced in `docs/clipboard/pod-firmware-brainstorm.md`.

## Pass / fail

- **Pass**: the round panel lights up and cycles red → green → blue full-screen,
  once per second, with brightness ramping 0→95 in steps of 5 on each cycle
  (this is exactly what `amoled_flush_rgb.c` does — nothing added).
- **Fail**: panel stays black, garbled, or shows the backlight/power rail on
  with no image. Any of these narrows the problem: power/reset sequencing
  vs. QSPI/PIO bring-up vs. display init-command sequence vs. something else
  not yet characterized — see `docs/clipboard/pod-firmware-brainstorm.md`
  for how to read the result.

## Build

Requires pico-sdk 2.1.0+ (this session used 2.3.1 at
`<ProgramFiles>\RaspberryPi\pico-sdk`, hardcoded as the default
`PICO_SDK_PATH` in `CMakeLists.txt` — override with `-DPICO_SDK_PATH=...` if
yours lives elsewhere), an `arm-none-eabi-gcc` on `PATH` for the target, and
**a native MSVC host compiler** for pico-sdk's own build-time host tools
(`pioasm`, `elf2uf2`) — these run on your PC, not the RP2350, and are a
separate requirement from the ARM cross-compiler.

The native compiler must come from a real Developer Command Prompt
environment (`vcvarsall.bat`), not just `cl.exe`'s folder added to `PATH` by
hand — `vcvarsall.bat` is what wires up `rc.exe`/`link.exe`/`INCLUDE`/`LIB`
together; skip it and the pico-sdk host-tool sub-builds fail with
"No CMAKE_CXX_COMPILER could be found" even though `cl.exe` itself is
reachable. On this machine the Windows SDK providing `rc.exe` lives at
`<WindowsKits>\10\` (this dev environment keeps installs off `C:\` — check
there before assuming the default `<WindowsKits>`
location), registered against Visual Studio 2026 Community.

Run as a real multi-line script (not one `cmd /c "A && B && C"` one-liner —
`%PATH%` inside a single command line is expanded once, up front, so
`vcvarsall.bat`'s additions get silently discarded if you try to layer the
ARM toolchain on top of it in the same line):

```bat
@echo off
call "<ProgramFiles>\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvarsall.bat" x64
set PATH=<ProgramFiles>\xpack-arm-none-eabi-gcc-15.2.1-1.1\bin;<ProgramFiles>\RaspberryPi\picotool-2.3.1;%PATH%
cmake -G Ninja -S "<repo>\tools\debug\pod-display-bringup" -B "<repo>\tools\debug\pod-display-bringup\build"
cmake --build "<repo>\tools\debug\pod-display-bringup\build"
```

Also needed, one-time, if not already true on your machine: the picotool
2.3.1 CMake package hardcodes its binary path as
`RaspberryPi\picotool\picotool.exe` (unversioned) regardless of where you
actually installed it — if yours lives at `picotool-2.3.1\`, copy
`picotool.exe` into a sibling `picotool\` folder so `find_package(picotool)`
resolves.

Output: `build/amoled_flush_rgb.uf2`.

## Flash

BOOTSEL drag-and-drop only for this brick — hold BOOTSEL while plugging in
the Pod (or while pressing its reset button, if wired), it enumerates as a
mass-storage device, drag `amoled_flush_rgb.uf2` onto it. No picotool-based
auto-deploy is set up yet.

## Notes

- USB is used only for `printf` debug output (`pico_stdio_usb`, CDC class,
  same cable used for flashing/power) — not the real Pod protocol. This is
  only viable for throwaway `tools/debug/` bricks; it must come out before
  real protocol work starts (different USB class than the decided single
  vendor-class Interrupt interface, ecosystem `CLAUDE.md` §4.3).
- `bsp/` is vendored, not shared with future bricks in this folder — later
  bricks (multicore, buffer pipeline, touch, USB) each get their own copy
  or their own subset, per the plan in `pod-firmware-brainstorm.md`. Never
  edit these files to "improve" them for this brick; if a change is needed,
  it belongs in the next brick that actually deviates from vendor behavior.
