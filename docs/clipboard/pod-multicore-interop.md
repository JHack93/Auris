# Pod multicore architecture & cross-core interop — brainstorm

Independent brainstorm (2026-09-15), not a decision. Ecosystem CLAUDE.md is
the contract this must fit inside: §4.1 (no polling anywhere), §4.2 (Service
is the only owner of real-world state — Pod is a view/controller), §4.5
(N-Pod support, though that's a Service-side concern, not this device's own
firmware), §5.3 (control channel = Interrupt IN/OUT, fixed 64-byte frames,
`ChangeStart`/`ChangeEnd` brackets any Pod-originated change per
src/Auris.Service/CLAUDE.md §16.3).

The WaveShare demo firmware (`auris-demo-materials` repo,
`WaveShare Resources/RP2350-Touch-AMOLED-1.43-Demo-V2.0/C/`) never launches
core1 anywhere — every example, including the full `lvgl_example`, is
single-core. There is no vendor reference for the split below; it's new
design work.

## RP2350 facts that shape this (confirmed via datasheet/SDK docs, not the demo)

- Dual-core, arch-selectable at build time: 2× Arm Cortex-M33 w/ FPU, or 2×
  Hazard3 RISC-V. 150 MHz. Pick Cortex-M33 — TinyUSB, LVGL, and the vendor
  BSP all assume Arm; RISC-V buys nothing here and forks the toolchain.
- 520 KB on-chip SRAM in **10 independent banks**, no PSRAM on this board
  (nothing in the demo firmware or BSP references PSRAM — worth a 30-second
  confirm against `WaveShare RP2350 Touch AMOLED datasheet.pdf` before
  treating it as fact, but nothing contradicts it). This is the entire
  budget: framebuffers, LVGL heap, both cores' stacks, USB buffers, protocol
  state, everything.
- Cross-core primitives, in increasing order of what I'd reach for:
  - **SIO mailbox FIFO** (2× 32-bit-word hardware FIFOs, one per direction) —
    same mechanism as RP2040. Fine for rare, small control-plane messages
    (boot handshake, a "core1 wedged" ping). Don't use it as the steady-state
    transport for per-frame/per-touch-event traffic — it's one shared
    resource per direction, easy to jam if more than one message *kind*
    contends for it.
  - **Hardware spinlocks** (32 of them) — mutual exclusion for anything both
    cores must touch directly (see shared-state section below).
  - **Hardware doorbells** (RP2350-only, `NUM_DOORBELLS` = 8) — a core rings
    a doorbell to raise a lightweight IRQ on the other core without pushing
    data through the FIFO. This is the right primitive for "wake the other
    core, it has work" — an SPSC ring buffer holds the data, the doorbell
    is just the wake signal, and the receiving core can sleep (`__wfe`)
    between doorbells instead of spinning. Keeps cross-core signaling
    consistent with §4.1's no-polling rule.
  - Note: `pico-sdk` issue #2222 proposes moving `multicore_lockout` from
    the legacy FIFO-IRQ mechanism to doorbells on RP2350 — this corner of
    the SDK is still moving. Pin an exact SDK version and actually test
    lockout/relaunch behavior on hardware rather than trusting docs.
- Cortex-M33 has no data cache for SRAM access here (unlike a Cortex-A
  design) — both cores see SRAM at uniform latency, so there's no
  cache-coherency problem to design around, just the ordinary "two masters,
  one memory" race conditions.

## Proposed core split

**Core 0 — "I/O core"**: TinyUSB device stack (`tud_task()` + all `tud_*`
calls), the control-channel protocol state machine (Handshake, StateSync,
ChangeStart/Delta/ChangeEnd framing), and the single authoritative
*local mirror* of Service's last-confirmed state (not authority — Pod never
owns truth per §4.2/§5.1, this is a read cache the renderer draws from).

**Core 1 — "Render core"**: LVGL entirely — tick, `lv_timer_handler()`,
every `lv_*` call, the touch driver (FT6146 I2C + IRQ — see below), and the
QSPI/PIO/DMA flush pipeline.

Why this split and not the reverse:

- LVGL is **not thread-safe**. Every `lv_*` call — including from an ISR or
  an input-device read callback — must happen from exactly one core. That's
  a hard constraint, not a style choice, so the only real question is which
  core hosts it.
- TinyUSB's `tud_task()` isn't hard-real-time, but starving it causes
  enumeration hiccups and dropped/delayed transfers. Software rasterization
  (arcs, anti-aliasing, animations) has non-trivial and *variable* per-frame
  cost. Pairing USB with the more variable-latency workload risks jitter on
  the thing users actually perceive as "does the mute button respond
  instantly" — the round-trip through USB, not the render itself. Full
  USB-stack treatment (descriptors, MS OS 2.0, suspend/resume, and why the
  typical TinyUSB example's spin-call-`tud_task()`-every-iteration loop is
  polling-shaped and worth replacing with a real sleep-until-signaled loop
  on Core 0) is split out into `pod-usb-stack.md` rather than duplicated
  here.
- Soft isolation benefit: a hang or bug in the much larger UI/graphics
  surface (LVGL + custom widgets) doesn't reach into the USB/protocol code.
  RP2350 has no MMU-grade hardware isolation between cores (TrustZone is a
  security boundary, not a robustness one for this purpose), so this is a
  discipline argument, not a guarantee — worth stating plainly rather than
  overselling it.

**Alternative (flag, don't dismiss)**: WaveShare's own `flush_dma` path is
already non-blocking (kicks a DMA transfer, returns immediately, signals
completion via a DMA-IRQ1 callback — see
`libraries/bsp/pio_qspi.c` / `bsp_dma_channel_irq.c`), so one could argue
everything fits on one core if the render loop truly never busy-waits.
Simpler (one owner, no cross-core plumbing), but couples USB timing to
whatever `lv_timer_handler()` does synchronously each tick — a busy
animation frame coinciding with a burst of Service traffic is exactly the
jitter scenario above. I'd lean toward the two-core split, but this is a
real trade worth deciding together rather than something I'd just assert.

## Touch ended up belonging entirely to Core 1 (a correction worth flagging)

My first instinct was "touch IRQ → Core 0, ship coordinates across." That's
wrong and worth explaining why, since it's a trap: LVGL's `indev.read_cb` is
an LVGL-facing callback — it has to run on whichever core owns LVGL, i.e.
Core 1. If the I2C touch read lived on Core 0, every touch sample would need
a cross-core hop just to reach the one place (LVGL widget logic) that
interprets it. Worse, Core 0 doesn't actually need raw (x, y) — it needs the
*semantic* result: "user started dragging the volume arc to 42%," "user
tapped mute." Those are exactly what LVGL widget event callbacks
(`LV_EVENT_PRESSED` → `ChangeStart`, `LV_EVENT_VALUE_CHANGED` → delta,
`LV_EVENT_RELEASED` → `ChangeEnd`) naturally produce on Core 1 already —
which maps directly onto the protocol's own `ChangeStart`/`ChangeEnd`
bracketing (src/Auris.Service/CLAUDE.md §16.3). So: FT6146 driver, its GPIO
IRQ (pin 20 in the demo BSP, edge-fall, pulled up —
`libraries/bsp/bsp_ft6146.c`/`.h`), and all touch interpretation stay on
Core 1 with LVGL. Only the already-interpreted semantic events cross to
Core 0.

## Cross-core data flow (concrete shape)

- **Core 0 → Core 1** (Service-confirmed state to render): a small
  **lock-free SPSC ring buffer** of fixed-size `RenderStateEvent` structs
  (event tag + value, a few bytes) in shared SRAM, `volatile` + `__dmb()`
  barriers — no spinlock needed on this hot path since it's single-producer/
  single-consumer. Core 0 rings a doorbell after pushing so Core 1 doesn't
  have to poll the buffer; Core 1 can `__wfe()` between LVGL ticks.
- **Core 1 → Core 0** (user intent: `ChangeStart`/delta/`ChangeEnd`):
  symmetric SPSC ring the other direction + doorbell. This path's latency
  matters more than render latency for the "feels instant" perception —
  it's the thing that turns into a USB Interrupt OUT frame.
- Reserve the SIO FIFO for rare control-plane use only (initial
  `multicore_launch_core1` rendezvous, a "core1 alive" liveness ping — see
  watchdog note below).
- Backpressure/overflow policy for both rings is an open question — same
  shape as the already-flagged Service-side "mailbox backpressure" item in
  `docs/clipboard/open-questions-misc.md`, worth resolving once, symmetric
  ally, rather than re-deriving per direction.

## Boot, stack safety, watchdog

- Core 0 boots, does clock/peripheral init, `multicore_launch_core1(...)`,
  then `tud_init()` and its event loop. Core 1 does display/touch/LVGL init
  and enters the tick loop.
- Size Core 1's stack deliberately rather than accept the SDK default —
  LVGL's software rasterizer plus custom widget draw callbacks (arcs,
  anti-aliasing) can be stack-hungry. Cortex-M33 has a real MPU; worth using
  it to place a no-access guard region below each core's stack so an
  overflow hard-faults instead of silently corrupting adjacent SRAM (10
  independent banks means it *will* corrupt something useful, not a nop
  region) — confirm the exact Pico SDK helper for this during
  implementation, I haven't verified the precise API name.
- RP2350 has **one shared hardware watchdog**, not one per core. A naive pet
  from Core 0 alone would mask a Core 1 hang (stuck LVGL draw, wedged I2C
  bus). Standard pattern: each core writes its own liveness counter to a
  known SRAM location every loop iteration; the actual watchdog pet (wherever
  it lives) only fires if *both* counters have advanced since the last check.
  A resulting reboot is cheap to recover from at the protocol level — it's
  just a fresh USB re-enumeration + `Handshake`, which §5.6 already handles —
  so leaning on "reboot and resync" instead of trying to recover a wedged
  core in place is reasonable.

## Power (secondary, but free)

Both cores can sleep (`__wfe`) between doorbell/IRQ wakes rather than spin —
lower heat/EMI, headroom under USB suspend. Not chasing battery life here
(nothing in the ecosystem doc suggests battery operation, and IMU/RTC —
which would matter for an always-on low-power mode — are explicitly out of
scope for this round), just noting it falls out of the design for free if
both cores are interrupt/doorbell-driven rather than polling loops.

## Debugging

RP2350 dual-core debugging over SWD differs from RP2040 (dual-core-aware
OpenOCD/probe-rs support, a debug mux) — worth confirming the toolchain
story early. Since Auris Pod's only USB traffic is the vendor
Interrupt/Bulk protocol (no CDC serial per the ecosystem doc), `printf`
has no USB path — pick UART or RTT for bring-up logging from both cores
without disturbing the protocol traffic, before writing much firmware code
that assumes `printf` works.

## Open questions to discuss

- Ring buffer depth and overflow policy (drop oldest? drop newest? assert?)
  for both directions.
- Exact MPU stack-guard mechanism/API to use.
- Whether the "core1 alive" liveness check should also gate the watchdog on
  a similar Core-0-hang check (Core 0 hanging is arguably worse — it drops
  USB entirely — so this may need to be checked from an independent
  source, e.g. hardware watchdog's own free-running behavior as backstop).
