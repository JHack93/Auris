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

## Real finding, hardware-tested (2026-09-17): single-interface WinUSB auto-binding fails

> **⚠ DISPROVEN 2026-09-18 — this section's conclusion is wrong, though its
> individual test results are correct.** A single vendor-class interface *does*
> get driverless WinUSB binding: hardware-confirmed, one device node, no
> composite parent, interface GUID registered and discoverable. See
> `pod-usb-composite-template.md` and the `single-interface/` project in
> `JHack93/rp2350-winusb-composite`.
>
> **The actual rule is that the MS OS 2.0 descriptor-set shape must match the
> device.** Feature descriptors (`WINUSB` compatible ID, `DeviceInterfaceGUIDs`)
> can be nested at three depths, and only one is right per device type:
>
> | Device | Features under | Result |
> |---|---|---|
> | Single interface | Set Header | **works** |
> | Single interface | Configuration Subset Header | `Code 28` |
> | Single interface | Function Subset Header | `Code 28` |
> | Composite, 2 interfaces | Function Subset Header (one per interface) | **works** |
>
> Function Subset Headers are the composite construct and are rejected on a
> non-composite device. **Why this section reached the wrong conclusion**: steps
> 1–4 and 7 used the Function Subset shape, step 8 used the Configuration Subset
> shape — both genuinely fail on a single-interface device — and the
> set-header-level shape was never tried. So the failures are real; the
> generalization from them is not. (An earlier note here suspected these steps
> were confounded by the nested-length defect below. They were not: all three
> shapes were retested with provably correct lengths and the outcomes stand. The
> length defect was a separate bug affecting only the composite firmware written
> afterwards.)

`tools/debug/pod-usb-winusb-bench/` set out to prove the vendor-class/MS OS
2.0/WinUSB transport works with exactly the shape the ecosystem doc commits
to: **a single vendor-class interface, no CDC** (§4.3/§5.3). It doesn't -
confirmed on real hardware, not inferred from documentation, via a rigorous
isolated bisection (each step below changed exactly one variable from either
a broken or a proven-working baseline):

1. Single vendor interface, `bDeviceClass=0x00` (textbook-correct for a
   single-interface device), Interrupt endpoints, MS OS 2.0 capability
   only → **`Code 28` (no driver), `USB\MS_COMP_WINUSB` never appears in
   Windows' compatible-ID list.**
2. Same, but Bulk endpoints instead of Interrupt (re-tested with a bumped
   `bcdDevice`, on the belief that Windows caches the driver-search verdict
   per hardware ID and won't re-evaluate a same-REV reflash — **this belief
   was never demonstrated; see the correction at the end of this file**) →
   **still Code 28.** Endpoint type is not the cause.
3. Same, plus the WebUSB BOS capability added back (2 capabilities,
   matching TinyUSB's own reference example's shape) → **still Code 28.**
   Capability count is not the cause.
4. Same, but `bDeviceClass=TUSB_CLASS_MISC`/IAD instead of `0x00` (still
   only one interface - not spec-conformant IAD usage, but cheap to test)
   → **still Code 28.** The device-class byte alone is not the cause.
5. **Control test**: TinyUSB's own unmodified `webusb_serial` example
   (composite CDC+Vendor, 2 interfaces, `bDeviceClass=MISC`/IAD, Bulk,
   both BOS capabilities, TinyUSB's own VID/PID/GUID) → **works
   perfectly**, no warnings, Windows notification, WinUSB bound
   automatically. Confirms the mechanism genuinely works on this machine -
   nothing about the Windows install itself is blocking it.
6. Same control firmware, VID/PID/GUID swapped to Auris's own placeholders
   (`PodIdentity.cs`), composite structure otherwise untouched → **still
   works.** Rules out VID/PID as the differentiator (disproves a "Windows
   has a device whitelist" theory floated mid-investigation).
7. **Decisive step**: same working firmware from (6), with *only* the CDC
   interface deleted (2 interfaces → 1, `bDeviceClass`/IAD left
   unchanged, bumped `bcdDevice` again) → **breaks, same `Code 28`, same
   missing compatible ID.** This is the one variable that, subtracted from
   an otherwise-proven-working baseline, reproduces the failure.

**Conclusion** *(disproven 2026-09-18 — see the banner at the top of this
section; the shape of the descriptor set, not the interface count, is what
these tests were actually varying)*: on this Windows installation, the MS OS 2.0 →
`USB\MS_COMP_WINUSB` compatible-ID injection that lets Windows auto-select
`winusb.sys` is only consulted for genuinely composite (2+ interface)
devices - plausibly because that path is what routes enumeration through
`usbccgp.sys` (the USB Generic Parent driver), and a single-interface
device never reaches it regardless of what `bDeviceClass` claims. Every
other candidate variable (VID/PID, device class byte, BOS capability
count, endpoint type) was tested both ways with no effect - this is the
one that matters.

**Step 8, same day - the "wrong descriptor shape" alternative theory was
also tested and disproven.** MS OS 2.0's own spec distinguishes a
Function Subset Header (explicitly for composite/multi-function devices,
scoping features to one interface among several) from placing feature
descriptors directly under the Configuration Subset Header (the
documented shape for a genuinely single-function device). Every failing
test above used a Function Subset Header even while single-interface -
raising a real possibility that the *shape*, not the interface count
itself, was the bug. Rebuilt with the documented single-function shape
(no Function Subset Header, `bDeviceClass` back to `0x00`, single BOS
capability) → **still Code 28, still no `MS_COMP_WINUSB`.** This
strengthens rather than contradicts the composite-devices-only
conclusion: within the single-interface constraint, no descriptor-shape
variation tested changes the outcome. On this machine, interface count
specifically - not a shape mistake - is the actual requirement.

**This directly contradicted the ecosystem's then-current single-vendor-
interface, no-CDC design** (CLAUDE.md §4.3/§5.3) — a real product/protocol
decision, not something to silently work around, which is why the
composite retest below was treated as a proposal to validate rather than
picked and shipped unilaterally. **Resolved 2026-09-17** — see "Composite
retest" below and "Open questions to discuss" at the end of this file;
root `CLAUDE.md` §5.3 and `src/Auris.Pod/CLAUDE.md` §2 now reflect the
working composite shape. (The raw bisection log this paragraph used to
point at, `pod-usb-winusb-bench/README.md`, has been deleted along with
the brick — its findings are fully captured in this file and
`src/Auris.Pod/CLAUDE.md` §2.)

### Composite retest: giving Pod a real second interface (2026-09-17, same day)

Rather than add a dummy interface purely to satisfy Windows, Data was
mapped onto ecosystem §5.3's already-planned, reserved-but-unimplemented
Bulk channel (firmware update/config payloads) - promoted from "shares
Control's interface" to "its own interface," which is what being
composite actually requires. Two designs tried so far, both real,
neither confirmed working yet:

9. **IAD-grouped single function**: Control (Interrupt, itf 0) + Data
   (Bulk, itf 1) grouped under one real Interface Association Descriptor,
   `bDeviceClass=TUSB_CLASS_MISC`/IAD at the device level, ONE Function
   Subset Header (scoped to itf 0, implicitly covering both interfaces
   via the IAD), Auris's `DeviceInterfaceGuid` on that one grant. Result:
   **progress, but still broken, in a new way.** Windows *did* select
   `usbccgp`/`Composite.Dev.NT` this time (`Corrispondente ID
   dispositivo: USB\COMPOSITE` in the Kernel-PnP event log) - the
   composite-routing wall from steps 1-8 is confirmed cleared. But
   `usbccgp` itself then failed to start: Device Manager `Code 10`,
   event log `Problema: 0xA, Stato problema: 0xC0000001`
   (`STATUS_UNSUCCESSFUL`) - a generic failure, before any per-interface
   child device (`MI_00`/`MI_01`) ever got created, which is also why the
   product name never appeared (child devices are where `iProduct`
   would've shown up). Real, novel data point: this is the first attempt
   in the whole investigation to get *past* the original `Code 28` wall
   into a different failure mode.
10. **Two independent interfaces, no IAD** (built and flashed same-day
    follow-up, 2026-09-17 evening): back to `bDeviceClass=0x00`, Control
    and Data as two separate (ungrouped) functions rather than one
    IAD-grouped pair. Rationale: IAD grouping two interfaces of the
    *identical* class (both `0xFF` vendor-specific) is less common in the
    wild than IAD grouping *different*-class interfaces (like CDC's own
    control+data, or HID+vendor); IAD isn't actually required for
    `usbccgp`/`USB\COMPOSITE` routing at all, only `bNumInterfaces > 1`
    is, so this tests the simpler, more standard shape instead of
    guessing why grouping same-class interfaces under one IAD specifically
    misbehaves. Control keeps its full grant (WINUSB + `DeviceInterfaceGuid`);
    Data gets only a bare WINUSB compatible-ID grant (no registry
    property/GUID of its own - nothing needs to discover it independently
    while unused). **Result: works.** `Get-PnpDevice -PresentOnly` shows
    the composite parent, `Auris Control` (`MI_00`), and `Auris Data`
    (`MI_01`), all `Status: OK`, `ProblemCode: 0`. Kernel-PnP event log
    confirms both interfaces matched `USB\MS_COMP_WINUSB` and bound
    `winusb.inf`/`WINUSB` cleanly (event 400/410, no problem events),
    distinct from step 9's `usbccgp` `Code 10`/`STATUS_UNSUCCESSFUL`
    failure at the same point in the log.

**Resolution: this closes the composite/WinUSB open question.** The
no-IAD, two-independent-interface shape is hardware-confirmed working end
to end. The decision and its rationale now live in `src/Auris.Pod/CLAUDE.md`
§2 (the authoritative, current source going forward) and root `CLAUDE.md`
§5.3 has been updated to match (previously described a single shared
interface). This file's bisection log above remains the detailed
investigation record but is no longer the place to look for the current
design. Loopback/heartbeat testing - the brick's original, still-unmet
purpose - is unblocked but was not run this session; the brick itself has
been deleted (findings fully captured, same cleanup pattern as every
other resolved bring-up brick in `pod-firmware-brainstorm.md`) rather than
kept around for that still-pending test.

### What the above did NOT capture, and what it cost (2026-09-18)

The record above states the composite/WinUSB *structure* correctly but never
recorded the MS OS 2.0 descriptor's **nested length arithmetic**. When
`src/Auris.Pod/` was written from this prose rather than from the (deleted)
brick's source, all three inner lengths came out wrong, and the device failed
with `Code 10` despite following the docs exactly.

**The rule, which nothing above states**: every `wSubsetLength` /
`wTotalLength` in an MS OS 2.0 descriptor set counts **its own header bytes**
as well as its children's. What the first draft of
`src/Auris.Pod/src/usb_descriptors.c` wrote, versus what is correct:

| Field | Written | Correct | Error |
|---|---|---|---|
| Function Subset #0 (Control) `wSubsetLength` | `0x98` (152) | `0xA0` (160) | omits its own 8-byte header |
| Function Subset #1 (Data) `wSubsetLength` | `0x14` (20) | `0x1C` (28) | same |
| Configuration Subset `wTotalLength` | `0xBC` (188) | `0xC4` (196) | same |
| Set Header `wTotalLength` | `0xCE` (206) | `0xCE` (206) | — correct |

**Why it survived review**: only the *outermost* total was right, so
`TU_VERIFY_STATIC(sizeof(desc_ms_os_20) == MS_OS_20_DESC_LEN)` passed and the
build looked clean. A total-size assert cannot catch inner lengths that are
wrong in compensating ways — which is precisely how this class of bug hides.
The fix is not a better assert but computing every length from named constants
so a wrong literal is unrepresentable.

**The decisive diagnostic**, more useful than the error code: check whether
`USB\MS_COMP_WINUSB` appears in each child's `CompatibleIds`
(`Get-PnpDeviceProperty ... DEVPKEY_Device_CompatibleIds`). Its absence means
Windows fetched the MS OS 2.0 set and **rejected** it. Critically, the composite
parent still reports `usbccgp` / `USB\COMPOSITE` and looks healthy while this is
wrong: composite routing and the WinUSB grant are independent mechanisms and
only the second reads MS OS 2.0. A secondary tell: a port-derived parent
instance ID (`...\A&2648020B&0&8`) rather than a serial-derived one
(`...\716F4DA814D79F65`) means Windows never got a usable serial string.

**Standing reference implementation**: rather than rely on prose again, a
minimal, hardware-confirmed, descriptors-only firmware is kept as its own
repository — `JHack93/rp2350-winusb-composite`. It carries no application logic
at all, so it stays a valid control experiment: if a future descriptor change
breaks enumeration, flash the template to confirm the host/machine is fine and
bisect from there. Confirmed working 2026-09-18 (all three nodes `Status: OK`,
both children `USB\MS_COMP_WINUSB` + `WINUSB`). It also ships
`tools/clean-usb-cache.ps1` and `tools/show-usb-state.ps1`.

**On the driver cache**: the earlier assumption that a stale cache *causes*
false failures was never demonstrated — the successful test reused already-burnt
IDs without trouble. Bumping `bcdDevice` per attempt is therefore a convenience,
not a requirement, and it leaves a `usbflags` entry behind per value (three had
accumulated by 2026-09-18). Prefer clearing the cache deliberately with the
template's script over rotating IDs to dodge it.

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

## `pico_stdio_usb`'s CDC path confirmed working on hardware (2026-09-16, `tools/debug/pod-multicore-bench/`)

Doesn't touch the vendor-class questions below at all — this used
`pico_enable_stdio_usb`'s CDC ACM path (same debug-only mechanism prior
bricks used for `printf`), deliberately, specifically to avoid gating
multicore/IPC learning on the still-open vendor-class risk above. Two
things worth recording from actually running it:

- **The "genuinely interrupt-driven, no app-level `tud_task()` polling
  loop" claim in the honesty-check section above held up in practice** —
  the brick's own Core 0 loop never calls `tud_task()` at all, and USB
  read/write worked correctly throughout an extended interactive session.
  This is consistent with, not new proof of, the claim already made above
  (`pico_stdio_usb`'s background low-priority IRQ handles it) — noted here
  because it's the first time that claim was actually exercised rather
  than read from SDK source.
- **New finding, host-side, not firmware-side**: a plain .NET
  `System.IO.Ports.SerialPort` needs `DtrEnable`/`RtsEnable` asserted
  before writes to a `pico_stdio_usb` CDC port succeed — without them,
  `Write`/`WriteLine` blocks until `WriteTimeout` and throws "the
  semaphore timeout period has expired," which reads exactly like a
  firmware hang but isn't one. `pyserial` doesn't hit this (asserts both
  by default). Worth checking first, before suspecting firmware, if a
  future Windows-host tool against any USB CDC brick sees writes silently
  fail. Full detail in `pod-multicore-interop.md`'s hardware-validation
  section.

## Open questions to discuss

- ~~The single-vendor-interface, no-CDC design (§4.3/§5.3) is not
  compatible with driverless WinUSB auto-binding on this machine~~ —
  **resolved 2026-09-17**: option (a) below (give Pod a real second
  interface, mapped onto the already-planned Bulk data channel) is
  hardware-confirmed working, see "Composite retest" above. Decision and
  rationale now live in `src/Auris.Pod/CLAUDE.md` §2; root `CLAUDE.md`
  §5.3 updated to match. Kept here for the discarded alternatives'
  reasoning: (b) a bundled/signed INF install via Auris Setup instead of
  driverless binding, which would have worked against ecosystem §2's
  "no manual driver installation" goal — not needed, not pursued; (c)
  whether the finding is Windows-version-specific — still only tested on
  one machine/build (`src/Auris.Pod/CLAUDE.md` §2.5), a real caveat on
  how far this generalizes, but not blocking since the working shape has
  no real downside over the originally-sketched one.
- ~~Whether TinyUSB's vendor class supports Interrupt endpoints natively or
  needs a custom class driver~~ — resolved, confirmed agnostic by reading
  `vendord_open()`/`usbd_edpt_open()` directly, no custom class driver
  needed; now recorded in `src/Auris.Pod/CLAUDE.md` §2.4 (the brick whose
  README this used to cite has been deleted, findings captured).
- Suspend-current compliance approach: real low-power suspend state vs.
  self-powered declaration.
- Real VID/PID/GUID values (already tracked as open in
  `docs/clipboard/winusb-backend.md`, not new here).
