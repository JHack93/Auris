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
- **The TE/tearing gap is flagged by the user as a plausible source of
  past trouble with this device**, not just an abstract completeness
  check — the panel's init sequence turns on TE output (DCS `0x35`) and
  the reference firmware silently never reads it. Concrete next action,
  not yet done: probe GPIO 18 on real hardware (the one unexplained gap in
  `bsp_co5300.h`'s pin table) for a TE pulse, and/or get working PDF
  tooling to read the two datasheet pin tables directly — this session's
  environment couldn't (`pdftotext`/`pdftoppm` unavailable, a `pip
  install` fix timed out over the network). Full detail and interim
  mitigation ideas in `pod-display-rendering.md`'s "Frame cadence"
  section.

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
hardware-level problem as a design problem or vice versa. **Not yet
started** — this is the next fresh session's first concrete task, see
"Where the next session picks up" below.

**P1, deferred to real hardware, not blocking P0**: the TE/tearing gap
(`pod-display-rendering.md`, "Frame cadence" section) — probe GPIO 18 for
a TE pulse, or get working PDF tooling to read the two datasheet pin
tables directly (this session's sandbox had neither `pdftotext`/`pdftoppm`
nor working network access to install a Python PDF library).

**Explicitly the user's call, not mine, carried forward from the files
above rather than repeated in full here**: the pending/optimistic-state
visual treatment and whether long-press/swipe get assigned meaning
(`pod-display-rendering.md`, `pod-touch-interaction.md`); the no-polling
judgment call on LVGL's timer-invoked touch read (`pod-touch-interaction.md`,
`pod-usb-stack.md`); whether TinyUSB's vendor class needs a custom class
driver for Interrupt endpoints, and the suspend-current compliance
approach (`pod-usb-stack.md`) — both need a source-level TinyUSB check or
a product decision, not something settled by reading vendor demo code.

## Where the next session picks up (2026-09-15 follow-up, dev-environment now ready)

Toolchain/build setup — previously flagged as "not yet captured
anywhere" — is now done and verified working on this machine:

- **pico-sdk 2.3.1** at `<ProgramFiles>\RaspberryPi\pico-sdk` (meets
  WaveShare's CMake floor of ≥2.1.0). No PICO_SDK_PATH env var set yet —
  the first project's CMake setup needs to either set it or reference the
  path directly.
- **picotool 2.3.1** (official prebuilt, matches the SDK version exactly)
  installed at `<ProgramFiles>\RaspberryPi\picotool-2.3.1`, on the user
  PATH. The earlier from-source build attempt in
  `<ProgramFiles>\RaspberryPi\picotool` (broken — MSVC `rc.exe`/Windows
  SDK not found) is untouched but unused/dead; safe to delete later.
- **ARM GNU Toolchain 15.2.1** (xPack build) at
  `<ProgramFiles>\xpack-arm-none-eabi-gcc-15.2.1-1.1`, now the **active**
  one on PATH. The prior 12.2.MPACBTI-Rel1 install is kept as a fallback at
  `<ProgramFiles>\ArmGnuToolchain` (removed from PATH, not deleted) —
  switch back only if 15.2.1 causes an unexpected build issue with this SDK
  version; nothing has actually validated 15.2.1 against pico-sdk 2.3.1
  yet, first real build is the test.
- CMake 4.4.3, Ninja 1.13.2, OpenOCD 0.12.0 (xPack) — all already current,
  no action taken.
- Still no SWD debug probe and no UART wiring (user's call, revisit only if
  bring-up gets stuck again). Debug logging plan for the isolated
  `tools/debug/` demos: `pico_stdio_usb` (SDK's built-in USB-CDC stdio) —
  no extra hardware needed, rides the same USB cable already used for
  flashing/power. This is *only* viable for these throwaway demos, not the
  real Pod firmware — it's a different USB class (CDC) than the decided
  single vendor-class Interrupt interface (ecosystem `CLAUDE.md` §4.3), so
  it needs to come out (or become a compile-time-optional composite
  interface) once real protocol work starts. Not a concern for P0 itself,
  which may not even need logging to show a pass/fail result.

Repo-structure decision made, not yet acted on: demo "bricks" live in
**`tools/debug/`** (already reserved for this in ecosystem `CLAUDE.md` §6),
one folder per topic, each a standalone CMake target with its own short
`README.md` stating what it proves and its pass/fail criteria — not a
separate repo. First folder to create: **`tools/debug/pod-display-bringup`**
for P0. None of this exists on disk yet.

**Concrete next actions, in order, for whoever (or whichever session)
continues this:**
1. Scaffold `tools/debug/pod-display-bringup/` — `CMakeLists.txt` pinned to
   the D:\ pico-sdk 2.3.1, a close-to-verbatim port of
   `examples/amoled/amoled_flush_rgb/amoled_flush_rgb.c` from
   `auris-demo-materials`.
2. Build it, flash via BOOTSEL drag-and-drop `.uf2` (no picotool-based
   auto-deploy set up yet — if that's added later, confirm it works before
   relying on it; BOOTSEL drag-drop is the known-good fallback either way).
3. Observe the real result against the "what happened last time" baseline
   above (black screen). Any outcome other than a match to the vendor's
   known-good pattern narrows down power/reset vs. QSPI/init-sequence vs.
   something else, per the categories already laid out earlier in this
   file.
4. Only once P0 passes: layer in the architecture this round already
   designed, in the order previously recommended — multicore split first
   (foundation), then the display buffer/pipeline strategy, then touch,
   then USB — each ideally getting its own `tools/debug/` brick rather than
   going straight into the real firmware.
