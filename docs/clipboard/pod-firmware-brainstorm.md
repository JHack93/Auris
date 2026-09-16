# Auris Pod firmware architecture — brainstorm index

Wraps the individual Pod firmware clipboard topics below, same role for Pod
that `todo.md` plays for Service topics. The first four were produced in one
independent brainstorm session (2026-09-15); `pod-usb-stack.md` and several
additions to the others (the banded-pipeline worked example, the icon
technique comparison, the "is this really interrupt-driven" honesty check)
came from a same-day follow-up round after the user pushed on specific
gaps — noted per-topic below rather than silently folded in. Grounded
against:

- Ecosystem `CLAUDE.md` — the contract these can't contradict, especially
  §4.1 (no polling), §4.2/§5.1 (Service is the only owner of real state,
  Pod is a view/controller that never assumes its own intent has taken
  effect until confirmed), §5.3 (USB control channel shape), §5.6
  (protocol versioning).
- `src/Auris.Service/CLAUDE.md` §16 (the already-decided v1 control-channel
  message catalog and `ChangeStart`/`ChangeEnd` bracket model) — Pod's
  firmware has to speak this protocol, not invent its own.
- The vendor reference material in the `JHack93/auris-demo-materials` repo
  (`WaveShare Resources/RP2350-Touch-AMOLED-1.43-Demo-V2.0/C/`) — WaveShare's
  official demo firmware, BSP drivers, and vendored LVGL for this exact
  board. Every hardware fact cited across these four files traces back to a
  specific file in there (paths given inline), not to guesswork. Notably:
  the vendor demo is entirely single-core and uses a naive full-framebuffer
  approach in its raw example — there's no vendor precedent for the
  multicore split or the partial-buffer sizing these files propose; that
  part is new design work.
- General RP2350/Pico SDK/LVGL facts confirmed via web search where the
  vendor material didn't cover them (SRAM size/banking, hardware doorbells,
  PIO block count, LVGL v9 partial-render docs) — cited inline in each file
  rather than asserted from memory.

**Scope note**: IMU (QMI8658) and RTC (PCF85063) were explicitly excluded
from this round by the user (2026-09-15) even though the board exposes
both — nothing below touches them. Touch (FT6146) stayed in scope.

| Topic | Covers |
|---|---|
| [pod-multicore-interop](pod-multicore-interop.md) | Core 0/Core 1 split (I/O core vs. render core) and why; SIO FIFO vs. hardware spinlocks vs. RP2350's new doorbells; the lock-free SPSC ring buffers carrying state-down/intent-up across cores; why touch ended up entirely on the render core; boot sequence, stack-guard, shared-watchdog liveness pattern; debugging story; points at `pod-usb-stack.md` for the interrupt-vs-polling honesty check rather than duplicating it |
| [pod-display-rendering](pod-display-rendering.md) | Confirmed CO5300/QSPI/PIO/DMA bus facts and a worked throughput number (bus turns out not to be the bottleneck — SRAM and CPU are), including a worked band-by-band pipeline example with real overlap numbers; why full-framebuffer is a non-starter and what the vendor's own partial-buffer LVGL port already gets right; LVGL v8-vs-v9 trade; round-display waste (mostly solved by the UI's own shape + AMOLED true-black); widget design for mute+arc; a full icon-technique comparison (image/font/procedural); confirmation that LVGL already only sends a frame when something's dirty; **the panel's init sequence explicitly enables MIPI DCS Tearing-Effect output (register `0x35`/TEON) that the reference firmware never wires up or reads** — real evidence of a synchronization gap, not just a theoretical one, plus a concrete unexplained GPIO (18) worth probing on hardware; interim tearing mitigations that don't depend on resolving it; the **pending/optimistic-state visualization problem**, which is a real product decision, not just plumbing |
| [pod-execution-optimization](pod-execution-optimization.md) | Flash-XIP-vs-SRAM placement (extending a pattern the vendor code already uses); compiler/LTO defaults; what PIO/DMA headroom exists vs. what's already spoken for; static allocation and LVGL's own heap sizing; why fixed-point-over-FPU folklore doesn't obviously apply here (Cortex-M33 has a real FPU); profiling approach |
| [pod-touch-interaction](pod-touch-interaction.md) | FT6146 is single-touch only, hardware fact, not a design choice; the tap/drag/long-press/swipe primitive set this implies; mapping drag/tap onto the already-decided `ChangeStart`/delta/`ChangeEnd` bracket model; the delta-coalescing problem (LVGL emits far more events than a 64-byte Interrupt frame cadence should carry); a judgment call on whether the vendor's IRQ-gated-but-timer-invoked read pattern satisfies §4.1's no-polling rule |
| [pod-usb-stack](pod-usb-stack.md) | The topic the first pass under-covered, added in a follow-up round. RP2350 USB is Full Speed only (confirms the 64-byte frame size isn't arbitrary); per-Pod serial from the boot flash chip's unique ID via `pico_unique_id`; what's already fixed at the Contracts level (`PodIdentity.cs` placeholders) vs. open firmware work (whether TinyUSB's vendor class supports Interrupt endpoints, real MS OS 2.0 implementation, suspend-current compliance); the fullest version of the "is this actually interrupt-driven" honesty check |

## Threads that cut across more than one file

- **Core placement decided display + touch belong together.** The
  multicore file's first-draft instinct (touch IRQ on the I/O core) was
  wrong and got corrected once the display file's widget-event model made
  clear that LVGL, not raw touch coordinates, is what produces the
  semantic `ChangeStart`/delta/`ChangeEnd` events Core 0 actually needs.
  Worth re-reading that correction in `pod-multicore-interop.md` even if
  only skimming the rest — it's the one place a first instinct turned out
  backwards.
- **The 75 MB/s display-bus number reframes priority.** Once the bus isn't
  the bottleneck, SRAM budget (520 KB total, no PSRAM, no vendor precedent
  for fitting a whole product's state in what's left after a framebuffer)
  and CPU-side rasterization time become the real constraints — this shows
  up in both the display and optimization files and should probably drive
  where hardware-in-hand profiling time goes first.
- **Not everything got an answer.** Several items are explicitly product
  decisions, not implementation detail, and are called out as needing the
  user rather than picked unilaterally: the pending/optimistic-state
  visual treatment, whether long-press/swipe get assigned meaning in v1,
  and the no-polling judgment call on LVGL's timer-invoked touch read.
- **The TE/tearing gap, resolved (2026-09-16).** The panel's init sequence
  turns on TE output (DCS `0x35`) and the reference firmware silently
  never reads it — confirmed as a real, reproducible defect on hardware,
  then fully investigated: GPIO 18 (the one unexplained gap in
  `bsp_co5300.h`'s pin table) is not a usable TE signal (zero edges,
  confirmed over a long continuously-rendering window), and PDF tooling
  was eventually gotten working (`pypdf`, since `pdftotext`/`pdftoppm`
  aren't available on this machine) to confirm the panel's native 60 Hz
  refresh rate directly from `AMOLED Display datasheet.pdf` rather than
  guessing it. No parameter-tuning mitigation fixes tearing without a
  real sync signal. Full detail, mechanism analysis, and the resulting
  UI-design constraint in `pod-display-rendering.md`'s "Frame cadence"
  and "Widget/component design" sections.

## Things intentionally not covered here

- IMU, RTC (out of scope this round, per above).
- Firmware update / OTA flow and the reserved Bulk USB channel — ecosystem
  §5.3/§9 already flags this as a future dedicated session, nothing new to
  add from this round.
- `tools/protocol-gen/` schema + generator itself (still not built, per
  `docs/clipboard/protocol-design.md`) — these files assume the v1 message
  catalog in src/Auris.Service/CLAUDE.md §16 as given, don't touch the
  generator question.

## Closing thoughts and TODO for whoever picks this up next

The single biggest lesson from this round isn't in any one file: **a
previous attempt at this device never got anything on the display at
all.** Everything above is real, cited architectural groundwork, but it's
groundwork for a *second* problem (how should Auris Pod's own design work)
layered on top of a *first* problem that was never actually solved (does
the display/QSPI/PIO/DMA path work on this hardware at all). Don't let the
volume of material above create false confidence about the first problem —
none of it has been run on real hardware, all of it is paper analysis
against vendor reference code and datasheets.

**Update (2026-09-15, same-day follow-up session) — the "what happened
last time" question is now answered.** The previous attempt was built with
a different AI assistant (a general-purpose web chat, files pasted in per
session, no access to this repo's own tooling), which generated the *whole*
architecture — multicore, LVGL, custom protocol — in large, mostly
unreviewed chunks, guessing at this specific hardware from general
knowledge rather than working from the vendored datasheets/demo. Build
succeeded, firmware flashed successfully, **but the panel stayed
completely black** — not garbled, not backlight-on-with-no-image, just
black, and the cause was never isolated because too many untested variables
(display init, LVGL, multicore, buffer sizing) were introduced at once with
no working baseline to fall back to. This directly confirms the P0
rationale below rather than changing it: a from-scratch verbatim vendor
demo is exactly the right first move, since it isolates the one thing that
was never actually proven to work on this physical unit.

**P0 — before any of the architecture above gets built**: reproduce
WaveShare's own `amoled_flush_rgb.c` (full framebuffer, no LVGL, no
multicore, no custom buffer sizing, nothing Auris-specific) close to
verbatim on the real board. The goal is narrowly to prove the vendor's own
known-working path actually works on this physical hardware/wiring, before
introducing any Auris-specific variable that could obscure a
hardware-level problem as a design problem or vice versa.

**PASSED (2026-09-15), on real hardware.** Scaffolded at
`tools/debug/pod-display-bringup/` (removed 2026-09-16 once this finding
was captured — see the toolchain gotchas above, hit and resolved during
this brick's build), flashed via BOOTSEL drag-and-drop. Observed: color
cycling (red → green → blue,
full-screen, once per second) and brightness control both correct, no
black screen, no garbling. This directly answers the "does the
display/QSPI/PIO/DMA path work on this physical unit at all" question from
the previous attempt — yes, it does. (The brightness pattern is a sawtooth
— ramp 0→95 then snap to 0 — by the vendor code's own design
(`brightness += 5; if (brightness >= 100) brightness = 0;`), not a bug.)

**Second brick, `tools/debug/pod-display-lvgl/` — also PASSED (rendering/
touch) and simultaneously surfaced a real defect (2026-09-15, brick
removed 2026-09-16 once its finding was captured).** Near-verbatim port
of the vendor's `lv_port`/`lvgl_example` LVGL integration (partial-buffer,
`enabled_direct_mode=false`, `lv_demo_widgets()`, touch wired in), built
and flashed the same way as P0. Widgets render and respond to touch
correctly. But dragging the demo's slider **horizontally**, at only
moderate speed, produced clearly visible tearing — a real,
hardware-confirmed instance of the TE/tearing gap this file's
`pod-display-rendering.md` companion had already diagnosed from source
alone (TEON enabled at init, never read). Full writeup in
`pod-display-rendering.md`'s "Frame cadence" section.

**P1, resolved (2026-09-16) — see below.** The TE/tearing gap
(`pod-display-rendering.md`, "Frame cadence" section) was fully
investigated in a third, dedicated brick and concluded — GPIO 18 is not
a usable TE signal on this board, and no amount of buffer-size/cadence
tuning fixes tearing without one. Not a dead end: the actionable outcome
is a UI-design constraint (keep animated regions small, within one
partial-flush band), also folded into `pod-display-rendering.md`.

**Explicitly the user's call, not mine, carried forward from the files
above rather than repeated in full here**: the pending/optimistic-state
visual treatment and whether long-press/swipe get assigned meaning
(`pod-display-rendering.md`, `pod-touch-interaction.md`); the no-polling
judgment call on LVGL's timer-invoked touch read (`pod-touch-interaction.md`,
`pod-usb-stack.md`); whether TinyUSB's vendor class needs a custom class
driver for Interrupt endpoints, and the suspend-current compliance
approach (`pod-usb-stack.md`) — both need a source-level TinyUSB check or
a product decision, not something settled by reading vendor demo code.

## Toolchain/build setup (2026-09-15, verified working end-to-end)

Full pico-sdk build on this machine — configure *and* build, not just
configure — is proven working. Three real gotchas were hit and resolved
(also recorded in this session's persisted memory); full detail inlined
here since the throwaway `tools/debug/` bricks that originally hosted this
writeup have since been removed once their findings were captured
(2026-09-16 cleanup — see "Where the next session picks up" below):

- **pico-sdk 2.3.1** at `<ProgramFiles>\RaspberryPi\pico-sdk`, **picotool
  2.3.1** at `<ProgramFiles>\RaspberryPi\picotool-2.3.1` (its CMake
  package hardcodes the binary path as a sibling unversioned `picotool\`
  folder — fixed by copying `picotool.exe` there), **ARM GNU Toolchain
  15.2.1** (xPack) at `<ProgramFiles>\xpack-arm-none-eabi-gcc-15.2.1-1.1`
  validated against pico-sdk 2.3.1 (a from-scratch build, not just
  configure).
- **The Windows SDK (for `rc.exe`, needed by pico-sdk's host-side
  `pioasm`/`elf2uf2` tools) was already installed**, at `<WindowsKits>\10\`
  — not the default `<WindowsKits>\10\`. No install
  was actually needed; the fix was building via a real multi-line
  `vcvarsall.bat`-based script rather than hand-assembling `PATH`.
- **Any RP2350/pico-sdk CMake build on this machine needs a real Developer
  Command Prompt environment (`vcvarsall.bat`), not just `cl.exe`'s folder
  added to `PATH` by hand** — `vcvarsall.bat` wires up
  `rc.exe`/`link.exe`/`INCLUDE`/`LIB` together for the *host*-side tools
  pico-sdk builds for itself (`pioasm`, `elf2uf2` — these run on the PC, not
  the RP2350, a separate requirement from the ARM cross-compiler). Skip it
  and host-tool sub-builds fail with "No CMAKE_CXX_COMPILER could be found"
  even though `cl.exe` itself is reachable. Must run as a real **multi-line
  script**, not one `cmd /c "A && B && C"` one-liner — `%PATH%` inside a
  single command line is expanded once, up front, so `vcvarsall.bat`'s
  additions get silently discarded if the ARM toolchain is layered on top
  in the same line:

  ```bat
  @echo off
  call "<ProgramFiles>\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvarsall.bat" x64
  set PATH=<ProgramFiles>\xpack-arm-none-eabi-gcc-15.2.1-1.1\bin;<ProgramFiles>\RaspberryPi\picotool-2.3.1;%PATH%
  cmake -G Ninja -S "<project dir>" -B "<project dir>\build"
  cmake --build "<project dir>\build"
  ```
- Still no SWD debug probe and no UART wiring (user's call, revisit only if
  bring-up gets stuck again). `pico_stdio_usb` remains the debug-logging
  plan for throwaway bricks only — real Pod firmware needs a different
  approach once the actual USB vendor-class protocol is in place (ecosystem
  `CLAUDE.md` §4.3), since CDC and the decided single vendor-class
  Interrupt interface aren't the same USB class.

Repo-structure decision (acted on, still current): demo "bricks" for
hardware-bring-up questions live in **`tools/debug/`** (ecosystem
`CLAUDE.md` §6), one folder per topic, each a standalone CMake target with
its own short `README.md` stating what it proves and its pass/fail
criteria — **while the question is still open**. Once a brick's finding is
folded back into the relevant clipboard doc (as all three display bricks'
findings now are, in `pod-display-rendering.md` and this file), the brick
itself is disposable — per-topic decision, not an automatic rule, but the
pattern followed for all three bricks below.

## Where the next session picks up

**Deliberate deviation from the order this file originally recommended**
(multicore split first, "foundation", then display buffer/pipeline, then
touch, then USB): the next brick is the **LVGL partial-buffer/banded
pipeline, single-core, before multicore** — not because multicore stopped
mattering, but because the banded double-buffer technique
(`pod-display-rendering.md`, "How the band pipeline actually overlaps") and
the TE/tearing gap it's meant to interact with are both genuinely novel,
untested-on-hardware design with no vendor precedent, exactly like P0's own
rationale for isolating one unproven variable at a time. Combining that
with multicore's own untested IPC/ring-buffer design in one next step would
risk the same "too many new variables at once" failure mode P0 was created
to avoid. Multicore is not dropped — it's next after this brick, per the
original order.

**Update (2026-09-15) — the above 4 steps are done.** `pod-display-lvgl`
passed on rendering/touch, and step 3's question got a real answer:
tearing does show up, confirmed on hardware, not just theoretically likely.

**Update (2026-09-16) — the anti-tearing investigation is also done,
concluded, and its brick removed.** Full plan was
`docs/clipboard/pod-antitear-test-plan.md` (kept for the methodology —
milestone-by-milestone hardware check-ins — even though its specific
technical predictions are now superseded by the actual result). Built a
custom (non-vendor-copied) deterministic tear-provoking scene, probed
GPIO 18 directly on hardware, and tried both a real TE-gated flush and
several fallback mitigations (buffer size in both directions, invalidation
coalescing, precise 60 Hz-matched cadence). **Result: GPIO 18 is not a
usable TE signal on this board (clean negative — zero edges over many
seconds of confirmed-live rendering), and no parameter-tuning mitigation
fixes tearing without a real sync signal** — cadence-matching visibly
changed the tear's *appearance* (smear → slowly-drifting single line) but
never stopped it occurring. Full technical writeup, including the
mechanism analysis for why buffer-size/coalescing don't help a
full-height animated element, is in `pod-display-rendering.md`'s "Frame
cadence" and "Widget/component design" sections — that's now the
authoritative source, not this file or the brick (removed once its
finding was captured, 2026-09-16 cleanup, same pattern as P0/`pod-display-lvgl`).

The actionable outcome is a **real UI/content-design constraint**: keep
Auris Pod's animated regions small enough to plausibly fit inside one
partial-flush band, rather than trying to fix tearing in the rendering
pipeline. This applies directly to whatever widget work comes next.

Multicore split remains next **after** the anti-tearing question, per the
original order — see `pod-multicore-interop.md` for the already-settled
design (SPSC ring buffers, doorbells vs. spinlocks, shared-watchdog
liveness) to build against when that time comes, not reinvent.
