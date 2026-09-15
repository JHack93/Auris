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

**P0 — before any of the architecture above gets built**: reproduce
WaveShare's own `amoled_flush_rgb.c` (full framebuffer, no LVGL, no
multicore, no custom buffer sizing, nothing Auris-specific) close to
verbatim on the real board. The goal is narrowly to prove the vendor's own
known-working path actually works on this physical hardware/wiring, before
introducing any Auris-specific variable that could obscure a
hardware-level problem as a design problem or vice versa. This was
proposed mid-session and not yet acted on.

**Open and unresolved — needed to even scope P0 properly**: what did "no
image appeared" actually look like last time — dead/black panel, backlight
on with no image, garbled or scrolling garbage, something else? This
wasn't answered in this round. It matters a lot: a dead panel points at
power sequencing/reset timing/pinout, garbled output points at the QSPI
clock/PIO program/init command table, and either changes where P0's
debugging should actually start.

**P1, deferred to real hardware, not blocking P0**: the TE/tearing gap
(`pod-display-rendering.md`, "Frame cadence" section) — probe GPIO 18 for
a TE pulse, or get working PDF tooling to read the two datasheet pin
tables directly (this session's sandbox had neither `pdftotext`/`pdftoppm`
nor working network access to install a Python PDF library).

**Not yet captured anywhere in this round, worth building before/during a
build session**: toolchain and build setup specifics — exact Pico SDK
version to pin (WaveShare's CMake requires ≥2.1.0), CMake toolchain/preset
setup, and the flashing/debugging method (UF2 drag-drop vs. SWD/picoprobe)
— none of the six files above touch this at all.

**Explicitly the user's call, not mine, carried forward from the files
above rather than repeated in full here**: the pending/optimistic-state
visual treatment and whether long-press/swipe get assigned meaning
(`pod-display-rendering.md`, `pod-touch-interaction.md`); the no-polling
judgment call on LVGL's timer-invoked touch read (`pod-touch-interaction.md`,
`pod-usb-stack.md`); whether TinyUSB's vendor class needs a custom class
driver for Interrupt endpoints, and the suspend-current compliance
approach (`pod-usb-stack.md`) — both need a source-level TinyUSB check or
a product decision, not something settled by reading vendor demo code.

**Recommendation for the fresh session, in order**: (1) get the "what
happened last time" answer if it's still available; (2) run P0 on real
hardware before writing a line of Auris-specific firmware code; (3) only
once P0 is proven, start layering in the architecture this round actually
designed — multicore split first (it's the foundation everything else
assumes), then the display buffer/pipeline strategy, then touch, then USB.
