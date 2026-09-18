# Driverless WinUSB on RP2350: root cause, disproven assumptions, final shape (2026-09-18)

> Filename says "composite" for historical reasons and because other docs cite it
> by that path; the session ended by moving *away* from composite. Don't rename
> without updating `pod-usb-stack.md`, `pod-firmware-brainstorm.md`,
> `src/Auris.Pod/CLAUDE.md` §2 and root `CLAUDE.md` §5.3.

Session record. The real firmware (`src/Auris.Pod/`) had been failing to start on
Windows with `Code 10` despite following `src/Auris.Pod/CLAUDE.md` §2 exactly,
which meant something from the successful 2026-09-17 brick had not made it into
the docs. This session found what, and then went considerably further.

**Three outcomes**, all hardware-confirmed on a WaveShare RP2350 Touch AMOLED
1.43" against Windows 11 Pro 26200:

1. The `Code 10` root cause was the MS OS 2.0 descriptor's **nested length
   fields**, which omitted their own headers.
2. **Composite is required neither for driverless WinUSB binding nor for multiple
   channels.** Both had been believed necessary and both drove real design
   decisions. What actually decides binding is the descriptor-set *shape*.
3. **Pod's final shape: one non-composite interface with four endpoints**
   (Interrupt pair + Bulk pair), one device node, both channels round-tripping.
   Decided by the user 2026-09-18; written into `src/Auris.Pod/CLAUDE.md` §2 and
   root `CLAUDE.md` §5.3.

Reference repo: `JHack93/rp2350-winusb-composite` (private, separate from this
monorepo — these are control experiments, not components). It holds three
projects, each flagged in its own README as a good reference or a
counter-example.

**Two pieces of code were deliberately left untouched this session**, both for a
fresh session. **Both were done on 2026-09-18 in that follow-up session** — kept
here with their outcomes, since the diagnosis below is what the work was aimed at:

1. **The firmware.** `src/Auris.Pod/src/usb_descriptors.c` still carried the three
   wrong lengths *and* the now-superseded composite shape. **Rebuilt wholesale**
   against `src/Auris.Pod/CLAUDE.md` §2, not patched: new `usb_descriptors.c`
   (DEVICE shape, every length computed), a new custom class driver
   `src/auris_link.c` (`CFG_TUD_VENDOR = 0`), `src/control_link.c` reworked onto
   it, and `src/pod_version.h` tying `bcdDevice` to the firmware version. The
   §3 multicore code was kept — it is the one part with a passing hardware
   result. Builds; descriptor bytes verified in the linked binary with
   `arm-none-eabi-objdump`, *not* left to the static assert, which is exactly
   what the original defect defeated. **Confirmed on hardware the same day**,
   including the full handshake round trip; the run surfaced one firmware bug
   (the `HandshakeRequest` TX-queue flush, `src/Auris.Pod/CLAUDE.md` §2.4) and
   two host-side WinUSB P/Invoke traps in the bench, none of which any amount of
   building or descriptor inspection could have caught.
2. **The test bench** (`tests/Auris.PodTestBench/`) **had to be checked and
   synchronised with the new decisions.** It was also left half-rebuilt by an
   interrupted session, so its state was treated as unverified in general, not
   only on the points below. Two things were already known, both since fixed:
   - It *compiles clean* — its problem was not build breakage, so a green build
     proved nothing here.
   - Its pipe selection (`PodDevice.cs`, the `WinUsb_QueryPipe` loop) kept the
     **last** IN and **last** OUT endpoint it saw and never checked pipe *type*.
     That worked when the interface had exactly two endpoints. Against the new
     four-endpoint interface it would silently select the **Bulk** pair instead
     of Interrupt — wrong channel, no error. **Now selects by endpoint type**,
     and prints all four pipes at startup so a descriptor fault localises before
     any protocol traffic runs.
   - Its `README.md` still described "enumerazione composita" as what it
     validates. **Rewritten.**

## Phases

**1. Framing, before any code.** Established that the successful composite brick
was never committed and is not recoverable (only the *display* bricks were
deleted in `9a9471b`; the USB brick was never tracked). So the prose in this file
and `src/Auris.Pod/CLAUDE.md` §2 was the only surviving record — exactly the
thing under suspicion. The failing firmware, by contrast, was still on disk
uncommitted, making it usable as a diff target. Decided to rebuild from first
principles rather than debug the failing tree, so the template would be a clean
artifact rather than a patched one.

**2. Disagreement on method, user's call taken.** Initial proposal was to use a
throwaway PID to sidestep Windows' driver cache. User rejected it: cleaning the
cache actively is better than leaving debris, the real IDs might be immutable in
a real product, and — decisively — the *successful* 2026-09-17 test had reused
already-burnt IDs without trouble, so the cache theory was an untested
assumption, not a finding. Proceeded with the real `VID_1209&PID_4155` throughout
and wrote a cleanup script instead. This was correct: see "Corrections to earlier
docs" below.

**3. Root cause found by inspection, before flashing anything.** Reading the
failing `usb_descriptors.c` against the MS OS 2.0 spec showed three of four
nested length fields omitted their own header bytes:

| Field | Written | Correct |
|---|---|---|
| Function Subset #0 (Control) `wSubsetLength` | `0x98` (152) | `0xA0` (160) |
| Function Subset #1 (Data) `wSubsetLength` | `0x14` (20) | `0x1C` (28) |
| Configuration Subset `wTotalLength` | `0xBC` (188) | `0xC4` (196) |
| Set Header `wTotalLength` | `0xCE` (206) | `0xCE` (206) — correct |

Only the outermost total was right, so the file's own
`TU_VERIFY_STATIC(sizeof(desc_ms_os_20) == MS_OS_20_DESC_LEN)` passed and the
build looked clean. A total-size assert structurally cannot catch inner lengths
that are wrong in compensating ways.

**4. Supporting evidence from the stale device node**, before any flash: the
ghost `PID_4155` entry still in Windows' registry listed `USB\COMPOSITE` and
`usbccgp` but **no `USB\MS_COMP_WINUSB`** in its `CompatibleIds`. That is the
signature of a descriptor set Windows fetched and *rejected* — promoting the
length theory from plausible to near-confirmed before touching hardware.

**5. Template built and confirmed.** Descriptors-only firmware, no multicore, no
watchdog, no protocol, so descriptors are the only possible variable. Every MS OS
2.0 length computed from named constants rather than written as a literal, which
is what actually prevents the bug — not a better assert. User cleaned the cache
(one dead node, three `usbflags` entries, zero installed driver packages) and
flashed. Result: composite parent plus `Control` (`MI_00`) and `Data` (`MI_01`),
all `Status: OK`, both children carrying `USB\MS_COMP_WINUSB` and bound to
`WINUSB`. Parent instance ID also changed from port-derived
(`...\A&2648020B&0&8`) to serial-derived (`...\716F4DA814D79F65`), showing the
old firmware never got far enough for Windows to accept its serial string.

**6. Checked whether anything *else* in the main project blocks it.** The
decisive evidence is the other agent's own `AURIS_POD_DIAG_USB_ONLY` build: it
strips multicore/watchdog/protocol down to `tusb_init` + a bare `tud_task()`
loop, making it functionally identical to the working template except for
descriptor bytes — and it still failed. So the descriptors fully explain the
failure. Also verified and found sound: Core 1 does pet the watchdog
(`interaction_sim.c`), so the dual-core condition in `watchdog.c` is satisfiable;
`control_link.c` correctly uses the per-instance `tud_vendor_n_*` API (true of the
composite firmware as it stood; the 2026-09-18 rebuild sets `CFG_TUD_VENDOR = 0`
and drives the endpoints itself, so that API is gone). Still
untested with working descriptors: the `__wfe()` sleep loop (the template used a
tight loop) and any actual traffic (the template moved zero bytes).

## Corrections to earlier docs, made this session

- **`bcdDevice` bumping is a convenience, not a requirement.** Previously stated
  as a necessity. Never demonstrated: the successful 2026-09-17 test reused burnt
  IDs, and this session reproduced both the failure and the fix under one fixed
  `bcdDevice` (`0x0100`). Each bump leaves a `usbflags` registry entry behind —
  three had accumulated. Prefer `tools/clean-usb-cache.ps1` in the template repo.
- **The MS OS 2.0 nested-length rule** added to `src/Auris.Pod/CLAUDE.md` §2.2
  and to this file's neighbour `pod-usb-stack.md`.
- **`tusb_init()`'s no-argument form does not compile against pico-sdk 2.3.1** —
  use `tud_init(BOARD_TUD_RHPORT)`. Added to §2.4.

## Later phases (7–10)

**7. Single-interface project, three shapes.** Rather than test one guess, the
MS OS 2.0 feature descriptors were made placeable at all three legal depths,
selectable with `-DMSOS20_SHAPE=DEVICE|CONFIG|FUNCTION`, with byte-identical
features, computed lengths and one fixed `bcdDevice`, so nesting was the only
variable. `DEVICE` worked on the first flash. `CONFIG` and `FUNCTION` both gave
`Code 28`. See the matrix below.

**8. Verified the part the device listing doesn't show.** A bound driver proves
nothing about discoverability, so the registry was checked directly:
`DeviceInterfaceGUIDs` present on the node, and a real interface path registered
under `HKLM\...\Control\DeviceClasses\{c8ddaaa3-...}`. That is what
`CM_Get_Device_Interface_List` enumerates — so Service's discovery works
unchanged.

**9. Dual-channel project.** The user's question — can one interface carry both
channels, avoiding duplicate devices — turned out to be yes, with one firmware
consequence found by reading TinyUSB's source rather than guessing (see the
checklist). Confirmed: one node, four pipes, `ECHO MATCHES` on both channels,
run from an **unelevated** shell.

**10. Tooling incident worth remembering.** The first pipe-inspection tool was a
PowerShell script embedding C# compiled at runtime with `Add-Type`. That produces
a randomly-named unsigned MSIL assembly in `%TEMP%` that P/Invokes into
`kernel32` and `winusb` — antivirus flagged it on sight
(`Gen:Variant.Application.MSILHeracles.33`), and the resulting "access denied"
was initially misdiagnosed as a sandbox restriction. Replaced by
`tools/PipeProbe`, a normal .NET console project. **Don't ship runtime-compiled
P/Invoke in a script**; it will trip AV on any machine, every run.

## Resolved same day: composite is NOT required

**Answered 2026-09-18, after the section below was written.** A second project,
`single-interface/` in the same reference repo, settled it. A single vendor-class
interface binds WinUSB driverlessly as **one device node** — no composite parent,
no child devices — with `DeviceInterfaceGUIDs` applied and a real interface path
registered under the GUID's device class, so Service's `CM_Get_Device_Interface_List`
discovery finds it with no code change at all.

**The real rule: the MS OS 2.0 descriptor-set shape must match the device.** The
feature descriptors can nest at three depths; only one is correct per device type.
All three were tested with byte-identical features, correct computed lengths, the
same `bcdDevice`, and a cleared cache between each — nesting was the only variable:

| Device | Features under | Result |
|---|---|---|
| Single interface | Set Header | **works** |
| Single interface | Configuration Subset Header | `Code 28` |
| Single interface | Function Subset Header | `Code 28` |
| Composite, 2 interfaces | Function Subset Header (one per interface) | **works** |

Function Subset Headers are the composite construct: accepted on a composite
device, rejected on a non-composite one. No shape serves both.

**Correction to the section below**: it suspected the original bisection's
single-interface failures were confounded by the nested-length defect. They were
not. Steps 1–4 and 7 used the Function Subset shape and step 8 used the
Configuration Subset shape — both genuinely fail on a single-interface device,
as now proven with correct lengths. Every result in that bisection was real; the
mistake was generalizing "single interface cannot work" from two shapes that
cannot, without ever trying the third. The length defect was a separate bug that
only affected the composite firmware written afterwards. The section below is
kept as the reasoning record, not as current fact.

**Decided by the user, 2026-09-18**: the third option — one interface carrying
both an Interrupt and a Bulk endpoint pair, giving a single device node *and*
both channels. Built and hardware-confirmed the same session
(`single-interface-dual-channel/`). Authoritative spec now lives in
`src/Auris.Pod/CLAUDE.md` §2.

## Complete knowledge checklist

Everything that makes the difference, in one place. `src/Auris.Pod/CLAUDE.md` §2
is authoritative for Pod; this is the working checklist, including the parts that
are about *diagnosing* rather than *specifying*.

### Descriptor requirements

- `bcdUSB >= 0x0210`. Below it Windows never requests the BOS descriptor, so MS
  OS 2.0 is never attempted at all. Hard gate.
- Non-composite device: `bDeviceClass = 0xFF`, one interface. Composite:
  `bDeviceClass = 0x00`, `bNumInterfaces > 1` (that alone routes to `usbccgp`;
  IAD is not required for it).
- **Shape must match the device.** Features under the Set Header for
  non-composite; under Function Subset Headers (one per interface) for composite.
  Configuration Subset Header on a non-composite device fails. No shape serves
  both.
- **Every `wSubsetLength`/`wTotalLength` includes its own header bytes.** Compute
  from named constants; a total-size static assert cannot catch inner lengths
  wrong in compensating ways.
- `dwWindowsVersion = 0x06030000` (Windows 8.1) — a minimum, not a target.
- Registry property name length `42` = `"DeviceInterfaceGUIDs\0"` × 2.
- `REG_MULTI_SZ` (type `7`) needs **two** terminators: string NUL + list NUL.
- GUID string carries braces, UTF-16LE.
- A Configuration Subset Header's `bConfigurationValue` is a **zero-based index**
  (`0`), not the configuration's own value (`1`).
- One BOS platform capability (MS OS 2.0). No WebUSB capability needed.

### TinyUSB specifics

- `tud_vendor_control_xfer_cb` **must be implemented** — the default weak version
  stalls every vendor request including Windows' MS OS 2.0 fetch. Match
  `wIndex == 7`.
- That hook is called by `usbd.c` for **every** vendor control request at device
  level, before any class driver — so it works with `CFG_TUD_VENDOR = 0`.
- `TUD_VENDOR_DESCRIPTOR()` hardcodes **Bulk**; hand-write descriptor bytes for
  Interrupt. The vendor class itself is endpoint-type-agnostic.
- **The stock vendor class cannot drive more than one endpoint pair per
  interface**: one tx and one rx stream per instance, and each extra IN endpoint
  overwrites the previous one's stream in `vendord_open()`. Four endpoints on one
  interface therefore need a custom class driver via `usbd_app_driver_get_cb`
  (driver array must be `static const`; `open()` returns bytes consumed; arm both
  OUT endpoints in `open()`).
- `CFG_TUD_VENDOR` must equal the number of vendor interfaces when the stock
  class *is* used — a short count leaves an interface unbound.
- `tusb_init()` no-arg form doesn't compile on pico-sdk 2.3.1 — use
  `tud_init(BOARD_TUD_RHPORT)`.
- Serial from `pico_get_unique_board_id_string()` (flash chip ID; RP2350 has no
  unique silicon ID).

### Host-side facts

- WinUSB exposes **every endpoint of an interface** as a pipe on one handle —
  which is why one interface can carry both channels.
- Device access works **unelevated** (loopbacks were run from an ordinary shell).
- `winusb.sys` binds **per device instance**, so N Pods = N nodes = N interface
  paths under the same GUID, distinguished by serial. Nothing per-Pod installs.
- **Never write an actual Windows driver for this.** It would need an INF, an EV
  certificate, Partner Center attestation signing and an admin install, for
  nothing WinUSB doesn't already give.

### Diagnosing

- **Decisive signal**: `USB\MS_COMP_WINUSB` in the device's `CompatibleIds`.
  Absent = Windows fetched and *rejected* the MS OS 2.0 set. The error code alone
  doesn't distinguish "rejected" from "never looked". A composite parent can look
  perfectly healthy (`usbccgp`, `USB\COMPOSITE`) while this is wrong — composite
  routing and the WinUSB grant are independent mechanisms.
- **Secondary tell**: port-derived instance ID (`...\A&2648020B&0&8`) instead of
  serial-derived (`...\716F4DA814D79F65`) means Windows never got a usable
  serial — enumeration broke early.
- `Code 28` = no driver matched. `Code 10` = matched but failed to start.
- A "configured" PnP event with no following "started" event means it never
  started.
- Driver cache: **bumping `bcdDevice` is a convenience, never demonstrated to be
  necessary** — the successful 2026-09-17 test reused burnt IDs, and this session
  reproduced both failure and fix under one fixed value. Each bump leaves its own
  `usbflags` registry entry (three had accumulated). Prefer
  `tools/clean-usb-cache.ps1`. **Do** clear the cache when switching between
  builds that share a `bcdDevice`.
- Tooling: `tools/show-usb-state.ps1`, `tools/PipeProbe` (real pipes + loopback),
  `tools/clean-usb-cache.ps1`, all in the reference repo.

### Process lessons

- The knowledge that broke the firmware was lost because a working brick was
  deleted after its findings were "folded into the docs" — but the prose captured
  the structure and not the arithmetic. **Keep a working reference implementation,
  not only a description of one.** That is what the reference repo now is.
- Counter-examples are worth keeping too: `single-interface/`'s `CONFIG` and
  `FUNCTION` builds exist so the failures stay reproducible rather than becoming
  folklore.
- Two conclusions in this repo's history were wrong not because tests were wrong
  but because a generalization outran them. Both were stated as
  "hardware-confirmed". Prefer recording *what was observed under which
  conditions* over the conclusion drawn.

## Superseded reasoning: why the composite requirement was doubted

> Kept as the reasoning record only. Its suspicion (that the length defect
> confounded the bisection) turned out to be **wrong** — see the correction
> above. Do not cite this section as fact.

**Not resolved, and it matters.** The 2026-09-17 bisection concluded that a
single vendor-class interface can never receive driverless WinUSB binding, and
that conclusion is what drove Auris to a composite two-interface design
(root `CLAUDE.md` §5.3, `src/Auris.Pod/CLAUDE.md` §2.1). It is now confounded:

- Steps 1–4, 7 and 8 — every *failing* single-interface test — used hand-written
  MS OS 2.0 descriptors, the same lineage that carried the length defect.
- Steps 5 and 6 — the *working* control tests — used TinyUSB's own unmodified
  example, where the lengths are correct by construction.
- Step 7, the "decisive" one, hand-edited that working example to delete CDC.

So "removing the second interface broke it" and "hand-editing the descriptor
introduced a length error" are indistinguishable on the surviving evidence. The
brick is deleted; we cannot check which steps had correct lengths.

**Cheap decisive test**: take the confirmed-working template, delete the Data
interface, recompute the lengths correctly, flash. If it enumerates and binds
WinUSB, the composite requirement is disproven and Auris could return to a
single-interface design. If it fails with `Code 28` and no `MS_COMP_WINUSB`, the
original finding stands and is now genuinely established rather than confounded.

Worth running either way: a confirmed *negative* would retire a doubt permanently,
and the composite shape is independently justified anyway (root `CLAUDE.md` §5.3
wants the Bulk data channel eventually). Not run yet — needs a flash cycle.
