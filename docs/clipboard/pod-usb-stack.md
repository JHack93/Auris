# Pod USB stack — brainstorm

Independent brainstorm (2026-09-15), added after a follow-up question
flagged that the first pass under-covered this. Not a decision.
Companion to `pod-multicore-interop.md` (Core 0 owns all of this) and
grounds against the already-placeholder-but-structurally-decided facts in
`src/Auris.Contracts/Protocol/PodIdentity.cs` and ecosystem CLAUDE.md §2/§5.3.

The vendor demo's own USB coverage is a bare hello-world
(`examples/hello_world/usb/hello_usb.c`, `auris-demo-materials` repo) —
enough to confirm TinyUSB + the SDK build correctly for this board, nothing
close to a vendor-class + MS OS 2.0 descriptor setup. That part is entirely
new design work, same caveat as the multicore split.

## Hardware ground truth

- RP2350's on-chip USB controller/PHY is **USB 1.1, Full Speed only**
  (12 Mbps; also does Low Speed for host mode, not relevant here) — no
  High Speed. Confirms the already-decided fixed 64-byte control-channel
  frame (src/Auris.Service/CLAUDE.md §16.1, referenced from
  `docs/clipboard/protocol-design.md`) sits right at the FS Interrupt/Bulk
  endpoint max packet size — not a coincidence to second-guess, just
  confirming the ecosystem's frame size choice is the natural fit for this
  silicon, not an arbitrary number.
- No unique per-chip silicon ID on RP2040/RP2350 themselves — the "unique
  ID" applications use comes from the external NOR **flash chip's** 64-bit
  unique serial, read via the SDK's `pico_unique_id` library
  (`pico_get_unique_board_id()`), cached at boot so it's cheap to read
  repeatedly without re-touching flash. This is a clean, no-provisioning-
  step answer to where the per-Pod USB serial number (ecosystem §4.5,
  `PodIdentity.VendorId`/`Serial`) comes from: format the 64-bit ID as a
  hex string (16 chars), well inside the 126-UTF-16-code-unit limit
  `PodIdentityPolicy.MaxSerialLength` already encodes on the Service side.
  No EEPROM, no manual per-unit programming step needed.

## What's already decided vs. what's still open

Already fixed at the ecosystem/Contracts level, Pod firmware just has to
implement it:

- Single vendor-class interface, Interrupt IN/OUT endpoints, 64-byte frames,
  no CDC/other standard class (ecosystem §4.3/§5.3).
- MS OS 2.0 Descriptors for driverless `winusb.sys` binding (ecosystem §2).
- `VendorId`/`ProductId`/`DeviceInterfaceGuid` are explicit **placeholders**
  in `PodIdentity.cs` (`0x1209:0x0001`, the pid.codes test PID, chosen
  specifically so it can't collide with a real product while the real
  choice is still open) — Pod's own descriptor tables need to track
  whatever this file ends up saying, not fork their own copy of the values.

Genuinely open, firmware-side:

- **TinyUSB's built-in vendor class (`CFG_TUD_VENDOR`, `tud_vendor_*` API)
  is documented and commonly used with Bulk endpoints** (its usual use case
  is WebUSB-style bulk data transfer). I could not confirm from available
  material whether the generic vendor class driver's endpoint handling is
  agnostic to endpoint *type* (Interrupt vs Bulk) as declared in the
  descriptor, or whether it assumes Bulk internally in a way that would
  need a custom class driver (registered via TinyUSB's
  `usbd_app_driver_get_cb` extension point) to get real Interrupt IN/OUT
  semantics. This is a real risk to resolve against TinyUSB's actual source
  early — before more protocol work assumes it "just works" — rather than
  something I'd assert either way without reading the driver code directly.
- **MS OS 2.0 implementation is genuinely fiddly, not a checkbox**: needs a
  BOS descriptor advertising a Microsoft OS 2.0 platform capability, a
  vendor-defined control request code the host uses to fetch the descriptor
  set, and a `tud_vendor_control_xfer_cb` (or equivalent) handler that
  serves it. Well-trodden ground for WebUSB-style devices in general, but
  needs to actually be built and tested against real Windows enumeration —
  matches the already-known-blocked status of `docs/clipboard/winusb-backend.md`
  ("implemented, unverified without firmware").
- **Suspend/resume compliance is an open question, not just an event
  handler.** Ecosystem protocol design already leans on USB suspend/resume
  for Service-down detection (`docs/clipboard/protocol-design.md`: "no
  periodic Service→Pod traffic exists at all" — detection is suspend/resume
  plus a lazy send-timeout), which means Pod's `tud_suspend_cb`/
  `tud_resume_cb` need to actually be implemented correctly for that
  Service-side logic to have anything to key off. Separately, USB bus-power
  spec requires a suspended device draw under ~2.5 mA unless it declares
  itself self-powered — an AMOLED panel plus an active RP2350 almost
  certainly can't hit that from a "do nothing different" suspend handler.
  Real options: drop the display/Core 1 into a genuine low-power state on
  suspend (dim/blank the AMOLED — cheap on this panel tech since black
  pixels are actually off, per `pod-display-rendering.md`), or declare the
  device self-powered if it in practice never runs off USB power budget
  alone. This is a product/compliance question worth raising with the user
  rather than picking silently.

## The "is this really interrupt-driven" honesty check

This came up directly in the follow-up question, and the honest answer is
**partially, and that's correct, not a gap to close at all costs**:

- TinyUSB's own architecture already splits ISR-level from process-level
  work: the hardware USB IRQ (`dcd_int_handler`, wired up automatically by
  the SDK/TinyUSB integration) decodes and queues what happened; `tud_task()`
  is the process-level function that drains that queue and calls back into
  application code. This split exists specifically because most USB
  operations aren't safe to run directly inside the ISR (confirmed by
  TinyUSB's own maintainer guidance — calling `tud_task()` straight from
  the IRQ can wedge on endpoint-disable operations).
- **Most TinyUSB example code — including, implicitly, what a first pass
  at Pod's main loop would look like if copied from a typical example —
  calls `tud_task()` in a tight `while(true)` loop with no sleep at all.**
  That's polling-shaped even though the underlying hardware access is
  IRQ-driven: the CPU never rests, it just checks "anything queued?" as
  fast as it can. The documented alternative — and the one worth actually
  building for Core 0 — is: the USB ISR (already wired by the SDK) also
  sets a flag/signals a semaphore; Core 0's loop does `__wfe()` until
  woken, calls `tud_task()` exactly once, goes back to sleep. That's
  genuinely interrupt-driven end to end and is what Core 0's loop should
  do, not the copy-pasted example pattern.
- LVGL's tick source is properly interrupt-driven in the vendor's own code:
  a hardware repeating timer fires every 1 ms and calls `lv_tick_inc(1)`
  from its own ISR (`add_repeating_timer_ms(...)` in
  `examples/lvgl/lvgl_image/lvgl_image.c`) — cheap, real IRQ, no polling.
  But the vendor's **main loop** that actually calls `lv_timer_handler()`
  (`examples/lvgl/lvgl_example/lvgl_example.c`: `while(true) { lvgl_ms =
  lv_timer_handler(); sleep_ms(lvgl_ms); }`) is a periodic wake/sleep cycle,
  not an event-only wake. This is inherent to any animated GUI, not a
  design shortfall: an arc-easing animation has to advance on a clock
  regardless of whether the user touched anything, so *some* periodic tick
  is unavoidable if smooth animation is a requirement. The ecosystem's §4.1
  "no polling" principle is aimed at not re-querying external *state*
  (Core Audio, USB device presence) on a timer — a render clock ticking to
  advance an animation frame is a different category of thing, and I'd
  treat it as compliant in spirit rather than something to eliminate.
  Worth confirming that reading matches the user's intent rather than
  assuming it, same as the touch-read question in
  `pod-touch-interaction.md`.
- Net: cross-core signaling (ring buffers + doorbells,
  `pod-multicore-interop.md`) and touch (`pod-touch-interaction.md`) are
  genuinely interrupt/IRQ-gated. USB needs a deliberate sleep-until-signaled
  loop instead of the example-code superloop to *become* interrupt-driven
  — it doesn't get there by default. LVGL's render tick is periodic by
  necessity and that's fine.

## Open questions to discuss

- Whether TinyUSB's vendor class supports Interrupt endpoints natively or
  needs a custom class driver — needs a source-level check, not a guess.
- Suspend-current compliance approach: real low-power suspend state vs.
  self-powered declaration.
- Real VID/PID/GUID values (already tracked as open in
  `docs/clipboard/winusb-backend.md`, not new here).
