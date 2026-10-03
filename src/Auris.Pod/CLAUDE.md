# Auris Pod — Component CLAUDE.md

> Status: draft, first broad version. §2–§6 fold in every hardware-confirmed finding and settled design decision produced so far; each section's own header states its confirmation status precisely (decided-and-hardware-confirmed vs. leaning-but-open vs. genuinely undecided) rather than implying the whole file is equally solid. The full investigation trails, rejected alternatives, and exploratory reasoning behind all of this live in `docs/clipboard/pod-*.md` (index: `docs/clipboard/pod-firmware-brainstorm.md`) — this file states outcomes and cites those for depth, per root `CLAUDE.md` §8's own convention, rather than re-deriving them. §7 (toolchain) and §8 (cross-cutting open product decisions) round out the practical and decision-tracking pictures. As of 2026-09-17, `src/Auris.Pod/` is a real, standing project (not a brick) implementing §3 (multicore) end to end — see its own `README.md`. **Its USB layer was rebuilt wholesale on 2026-09-18** against §2 (single non-composite interface, four endpoints, DEVICE-shape MS OS 2.0 set, own TinyUSB class driver), replacing the superseded composite shape and its descriptor-length defect; the §3 multicore code was deliberately kept, since it is the one part with a passing hardware result. The rebuild is **hardware-confirmed, 2026-09-18**: one device node with `USB\MS_COMP_WINUSB` and no `USB\COMPOSITE`, a serial-derived instance ID, four pipes on one WinUSB handle, and a full `HandshakeRequest` → `Handshake` → bracketed-intent round trip against `tests/Auris.PodTestBench/`. One firmware bug was found by that run and fixed (the TX-queue flush on `HandshakeRequest`, §2.4) — it was invisible to the build and to descriptor inspection alike. What that run did **not** cover is the Pod as a real duplex peer: the bench only ever speaks when a human types, so the firmware has never seen Service-originated traffic arriving on its own initiative. The phased plan for that is `docs/clipboard/pod-duplex-test-plan.md`. The WinUSB test bench (`tests/Auris.PodTestBench/`) was synchronised in the same pass: it now selects the Control pipes by endpoint *type* and lists all four pipes at startup. **The display is no longer deferred as of 2026-09-19** — §4.9's on-Pod debug screen is built and hardware-confirmed, bringing up the CO5300 panel over a PIO/DMA bus in the real firmware for the first time (`src/display/`, `src/ui/`). **Touch and LVGL landed 2026-09-20 and are hardware-confirmed** — the GUI phase opened with its assets (§4.6's icon fonts, §4.5's per-state icons and colours) and closed with a working screen: LVGL v8.4.0 vendored and bound to the existing `src/display/` layer (§4.10), the FT6146 driving it as an `lv_indev` (§5.1), and `src/ui/main_screen.c` carrying the arc, the mute toggle and §4.5's state replacement. Confirmed on hardware the same day: the panel renders, the byte order is right, touch tracks, taps land, the arc syncs to Service's value and holds the user's between gesture and confirmation. Four defects were found by that session and fixed — all four are recorded in §5.4, because every one of them was invisible to the build and three were invisible to reading the code. The debug screen (§4.9) is deliberately out of the build and kept as the LVGL-free fallback. **`AudioName` reached the screen the same day** — it had been parsed and dropped since before there was a UI, which left the mute glyph hardcoded to the microphone pair with no way for Service to correct it; the endpoint's direction now picks the glyph and its alias is shown under the arc, with the link indicator moved to the rim (§4.5). The test bench was fixed in the same pass: it had the `audio-name` command but sent the frame raw, so it never reproduced Service's own send triggers or its ordering (§8). What does not exist yet: the dev-tools panel that replaces it, the settings panel, and any use of long-press or swipe. Core 1's self-driving interaction simulator was **removed on 2026-09-19**, once the duplex campaign it existed for had closed (all phases passed): the core now runs the debug screen, beats for the watchdog, and replays host injections, and is otherwise clear for the UI (§3.2). §2.8 (2026-09-19) — the three-value split behind the control and the `Unanswered` state — is implemented and hardware-confirmed, with only its widget half (hidden controls, spinner) still waiting on LVGL. **Phase 6 of the duplex campaign passed on 2026-09-19** and was what the screen unblocked; see `docs/clipboard/pod-duplex-test-plan.md`. §4.5's "no controllable state, no controls" rule was decided in the same pass.

## 1. Scope

Auris Pod's role, responsibilities, and its place in the ecosystem are defined in root `CLAUDE.md` §3 (component table) and §5.1/§5.3 (interoperability role) — not restated here. This document owns only Pod-specific implementation detail that root `CLAUDE.md` explicitly defers to it. IMU (QMI8658) and RTC (PCF85063) are explicitly out of scope throughout this file (user call, 2026-09-15) even though the board exposes both.

## 2. USB Transport & Enumeration

Decided and hardware-confirmed **2026-09-18**, superseding the composite design this section carried on 2026-09-17. Every claim below was verified on real hardware against a real Windows install, one variable at a time, and each shape is preserved as a runnable project in `JHack93/rp2350-winusb-composite` — a working reference implementation rather than only a description of one, specifically because the previous round of knowledge was lost when a working brick was deleted after being "written up".

Session record and the full working checklist (including diagnosis technique and the parts that are about debugging rather than specifying): `docs/clipboard/pod-usb-composite-template.md`. Historical bisection trail, now carrying corrections: `docs/clipboard/pod-usb-stack.md`. This section states the decision and the reasoning that generalizes; it does not repeat those trails.

### 2.1 Device shape: ONE vendor-class interface carrying FOUR endpoints

**Decided 2026-09-18, hardware-confirmed end to end.** Auris Pod enumerates as a **single, non-composite vendor-class interface with four endpoints** — an Interrupt pair (Control) and a Bulk pair (Data) — presenting as **one device node** in Device Manager. No composite parent, no `MI_00`/`MI_01` children, no `usbccgp`, no IAD.

This supersedes both earlier designs: the single-interface/single-channel sketch in root `CLAUDE.md` §5.3, *and* the composite two-interface shape this section previously specified. The reference implementation is `single-interface-dual-channel/` in `JHack93/rp2350-winusb-composite` — confirmed with all four pipes enumerated and both channels round-tripping data. Full session record: `docs/clipboard/pod-usb-composite-template.md`.

**Device-level descriptor fields that are load-bearing**:

- `bcdUSB = 0x0210`. Below `0x0210` Windows never requests the BOS descriptor, so the MS OS 2.0 path is never even attempted. This is a hard gate, not a nicety.
- `bDeviceClass = 0xFF`, subclass and protocol `0x00`. A single vendor-defined function. (The composite shape used `0x00` instead; that value is what routes a multi-interface device to `usbccgp`.)
- `bNumInterfaces = 1`, `bNumEndpoints = 4` on the one interface descriptor.
- `iSerialNumber` must resolve to a real string — see §2.4. Windows falls back to a hub/port-derived instance ID when it can't get one, which is itself a useful failure signal (§2.2).

**Two things that were believed to be requirements and are not** (both disproven on hardware 2026-09-18, after driving a real architecture decision for a day):

1. **Composite is not required for driverless WinUSB binding.** The deciding variable is the MS OS 2.0 descriptor *shape*, not interface count (§2.2).
2. **Composite is not required for multiple channels.** A single interface may carry as many endpoints as the hardware allows, and WinUSB exposes every one of them as a pipe on one handle. A host calls `WinUsb_Initialize` once and addresses pipes by id.

**Why this shape rather than composite, given both work.** One device node is the visible outcome the user wanted. The deciding technical argument is asymmetric future cost: adding *endpoints* to an existing interface is invisible to the host and keeps one node, whereas adding an *interface* later makes the device composite — more nodes, a different MS OS 2.0 shape, and a changed hardware-ID footprint on every already-deployed Pod. Declaring both channels now costs nothing at runtime (unused endpoints sit idle) and means the descriptor set never has to change again. Composite remains a valid fallback and is still documented in that repo's `composite/` project, but choose it only if separate child devices are actually wanted.

**On the earlier IAD finding**: an IAD-grouped composite variant (`bDeviceClass = TUSB_CLASS_MISC`, one Function Subset Header covering both interfaces) got Windows to select `usbccgp`/match `USB\COMPOSITE`, but `usbccgp` then failed to start (`Code 10`, `STATUS_UNSUCCESSFUL`) before any child device was created. That result stands, but its interpretation never separated the IAD from the descriptor-shape difference that accompanied it, and it is now moot for Pod. Do not cite "IAD is broken on this machine" as established.

### 2.2 MS OS 2.0 descriptor set — the shape rule, and the length rule

Two independent traps live here. Both fail *silently*: the firmware builds, the device enumerates, and Windows simply declines to grant WinUSB.

#### The shape must match the device

Feature descriptors (`WINUSB` compatible ID, `DeviceInterfaceGUIDs` registry property) can nest at three depths in an MS OS 2.0 set. Only one is correct per device type — hardware-confirmed with byte-identical features, correct lengths, one `bcdDevice` and a cleared driver cache between each, so nesting was the only variable:

| Device | Feature descriptors under | Result |
|---|---|---|
| **Single interface (Pod's shape)** | **Set Header** | **works** |
| Single interface | Configuration Subset Header | `Code 28` |
| Single interface | Function Subset Header | `Code 28` |
| Composite, 2 interfaces | Function Subset Header, one per interface | works |

Function Subset Headers are the *composite* construct and are rejected on a non-composite device. **Pod therefore has no Configuration Subset Header and no Function Subset Header at all** — the compatible ID and registry property sit directly under the Set Header. Pod's set is:

```
Set Header                                         10 bytes
  Compatible ID "WINUSB"                           20 bytes
  Registry Property DeviceInterfaceGUIDs          132 bytes
                                                 ---------
  Set Header wTotalLength                         162 bytes
```

#### Nested lengths include their own header

Every `wSubsetLength`/`wTotalLength` counts its own header bytes as well as its children's. Pod's current shape has no nested subsets, which removes most of the exposure — but the rule must survive in this document, because the 2026-09-17 composite firmware was destroyed by it: three of four lengths omitted their own headers while the outermost total stayed correct, so the file's `TU_VERIFY_STATIC` on total size still passed and the build looked clean. Windows fetched the set, rejected it, and the device showed `Code 10`.

**Compute every length from named constants; never write a literal.** A total-size assert structurally cannot catch inner lengths that are wrong in compensating ways — that is exactly how this class of bug hides. (For the record, the composite shape's correct values were: Control function subset `160` = 8 + 20 + 132, Data function subset `28` = 8 + 20, configuration subset `196` = 8 + 160 + 28, set header `206` = 10 + 196.)

#### Byte-level details that are easy to get wrong

- **`dwWindowsVersion = 0x06030000`** (Windows 8.1). This is the *minimum* version the set applies to, not a target.
- **Registry property name length is 42** — `"DeviceInterfaceGUIDs\0"` is 21 UTF-16 code units × 2 bytes. The trailing NUL is counted.
- **`wPropertyDataType = 7` (`REG_MULTI_SZ`)**, so the data needs **two** terminators: one NUL ending the GUID string, one NUL ending the list. Pod's data length is 80 = 76 (38-char GUID × 2) + 2 + 2.
- **The GUID string includes braces and is UTF-16LE**: `{C8DDAAA3-A0C3-4218-BA77-56904F1DAAF7}`, matching `PodIdentity.DeviceInterfaceGuid` (`src/Auris.Contracts/Protocol/PodIdentity.cs`). This GUID and the VID/PID are duplicated by hand on both sides, not generated — root `CLAUDE.md` §5.4's generator covers control-channel messages only — and a mismatch is silent: the Pod enumerates and binds WinUSB, and Service simply never discovers it, since discovery is keyed on the GUID (inferred from the discovery path 2026-09-21, not provoked on hardware).
- **Never request idle (selective) suspend.** No `DeviceIdleEnabled` registry property, or anything like it, may be added to this set (decided 2026-10-02). WinUSB suspends a device on its own while the PC is awake only when the device opts in this way; the power plan's "USB selective suspend" setting does not override that. A Pod is a control the user reaches for at any moment, so it must never be put to sleep under them. Today the set declares only the compatible ID and `DeviceInterfaceGUIDs`, and the Pod's `Device Parameters` key on the dev machine has no `DeviceIdleEnabled`. A suspend the Pod does see means the PC is asleep or the device disabled (§2.7).
- **If a Configuration Subset Header is ever used** (it is not, in Pod's shape), its `bConfigurationValue` field is a **zero-based index** — `0` for the first configuration, *not* the configuration descriptor's own `bConfigurationValue` of `1`.

#### Diagnosing a rejection

The decisive signal is **whether `USB\MS_COMP_WINUSB` appears in the device's `CompatibleIds`** (`Get-PnpDeviceProperty -KeyName DEVPKEY_Device_CompatibleIds`). Present means Windows accepted the set and injected the compatible ID; absent means it fetched and *rejected* it, which points at the descriptor's own contents. The error code alone does not distinguish "rejected the descriptor" from "never looked". A secondary tell: a serial-derived instance ID (`USB\VID_1209&PID_4155\716F4DA814D79F65`) means the serial string descriptor was read and accepted, whereas a port-derived one (`...\A&2648020B&0&8`) means Windows fell back to hub topology and enumeration broke early.

Ready-made tooling for both checks lives in the reference repo: `tools/show-usb-state.ps1` (device nodes, problem codes, compatible IDs), `tools/PipeProbe` (opens the device via WinUSB and lists its real pipes, with an optional loopback), and `tools/clean-usb-cache.ps1`.

#### Consequence for Auris Service: none

The single interface publishes `DeviceInterfaceGUIDs`, so Windows registers exactly one device-interface path per Pod under that GUID. Service's discovery-by-GUID (`src/Auris.Service/CLAUDE.md` §9, `UsbPodDiscovery`) sees one path per Pod and opens it — the same code that worked against the composite shape, unchanged. Multi-Pod (root `CLAUDE.md` §4.5) is unaffected: `winusb.sys` binds per device instance, so N Pods produce N nodes and N interface paths under the shared GUID, distinguished by serial. Nothing is installed per Pod, ever.

**Both channels are reached through that one handle.** `WinUsb_QueryPipe` enumerates all four pipes; Service selects by endpoint id and type rather than by opening a second device. The existing "first Interrupt IN/OUT pair" selection in `WinUsbPodTransport` (`docs/clipboard/winusb-backend.md`) already does the right thing here. Device access also works **unelevated**, confirmed by running the loopbacks from an ordinary shell — relevant because Service runs as a least-privilege virtual account (`src/Auris.Service/CLAUDE.md` §10.7).

### 2.3 Endpoint layout

One interface, `bNumEndpoints = 4`:

| Channel | Endpoint | Direction | Type | Max packet | Interval |
|---|---|---|---|---|---|
| Control | 0x01 | OUT | Interrupt | 64 bytes | 1 ms |
| Control | 0x81 | IN | Interrupt | 64 bytes | 1 ms |
| Data | 0x02 | OUT | Bulk | 64 bytes | 0 (ignored for Bulk) |
| Data | 0x82 | IN | Bulk | 64 bytes | 0 (ignored for Bulk) |

64 bytes is the Full-Speed maximum for both Interrupt and Bulk — not an independent choice, and not a coincidence relative to the 64-byte control-channel frame (`src/Auris.Service/CLAUDE.md` §16.1): the RP2350's on-chip USB PHY is Full Speed only (12 Mbps, no High Speed), so 64 bytes is the ceiling either way. 1 ms is TinyUSB's lowest-latency Interrupt polling interval.

**Channel exclusivity is a deliberate design rule, not a limitation**: when the Data channel is in use (bulk config payloads — firmware updates no longer use it, they go through the boot ROM's loader, §10), Pod holds off other functionality until it completes (user's decision, 2026-09-18). That removes any concurrent-channel design problem — the two pairs are never active at once.

**Framing on the Control channel: one transfer carries one or more WHOLE frames; a frame never spans two transfers** (decided 2026-09-18, bilateral — mirrored in `src/Auris.Service/CLAUDE.md` §16.1). USB preserves transfer boundaries end to end, and the largest frame in the catalog is 26 bytes against a 64-byte max packet, so a frame physically cannot be split. Pod therefore buffers nothing across transfers: a malformed transfer is discarded whole and the next one starts clean, which makes a persistent parser desync *structurally* impossible rather than something to recover from. This replaces the byte-stream reassembly the firmware carried while it used TinyUSB's stock vendor class, whose FIFO API erased packet boundaries and so forced frame lengths to be inferred from the message ID — along with an invented flush-and-resync recovery that no part of the protocol specified. Pod still parses each transfer as a *sequence* of frames rather than assuming exactly one: Service sends one frame per write today, but nothing in the wire format forbids coalescing and tolerating it costs a loop.

### 2.4 TinyUSB implementation notes

**Pod needs its own TinyUSB class driver — `CFG_TUD_VENDOR = 0`.** This is the one structural consequence of the four-endpoint shape, and the reason is specific: TinyUSB's stock vendor class keeps exactly **one** tx stream and **one** rx stream per instance. Given four endpoints on one interface, `vendord_open()` opens all four at hardware level, but each additional IN endpoint *overwrites* the previous one's stream (`tu_edpt_stream_open(&p_vendor->tx.stream, desc_ep)` inside its endpoint loop) — so only the last IN/OUT pair stays reachable through the `tud_vendor_n_*` API, and the other pair is open but unusable. Read from source, not assumed.

The replacement is a ~140-line class driver registered through the weak `usbd_app_driver_get_cb` hook, driving both pairs with `usbd_edpt_xfer()` directly. Reference implementation: `single-interface-dual-channel/src/auris_link.c` in `JHack93/rp2350-winusb-composite`; Pod's own is `src/auris_link.c`, which carries the Control channel and parks the Data one instead of looping packets back. Points that matter when writing the real one:

- **This is firmware, not a Windows driver.** TinyUSB calls its internal endpoint handlers "class drivers". Windows still binds its own in-box `winusb.sys` — nothing is installed, signed or INF-described on the host. Writing an actual Windows driver would mean an INF, an EV code-signing certificate, Partner Center attestation signing and an admin install step, for no benefit WinUSB doesn't already provide. Never do it for this device.
- **The driver array must stay valid for the lifetime of the stack** — `static const`, as TinyUSB's own comment on the hook requires.
- **`open()` must return the number of descriptor bytes it consumed**, and should open every endpoint the interface declares rather than a fixed pair — that generality is the whole point.
- **Arm both OUT endpoints in `open()`**, so the host can send on either channel immediately.
- **Re-arm an OUT endpoint only after its reply has been handed off**, so a buffer is never reused while a transfer still references it.
- **Outbound frames are queued, not written straight to the endpoint** (decided 2026-09-18, a real addition over the reference implementation, which only ever echoes one packet at a time). Only one transfer can be in flight per endpoint, but the protocol legitimately produces bursts — a `ChangeStart`, several deltas and a `ChangeEnd` can all drain from the Core 1 intent ring in a single pass. `src/auris_link.c` keeps a 16-slot TX queue and kicks the next transfer from the IN endpoint's own completion callback. **On a full queue it drops the newest frame, not the oldest**: everything already queued has been accepted, and a dropped `ChangeEnd` is recovered by Service's `change-timeout-ms` (`src/Auris.Service/CLAUDE.md` §16.3), whereas a dropped `ChangeStart` would leave later deltas unbracketed — strictly worse. This is the transport-side counterpart of the still-open cross-core ring overflow policy (§3.5), decided on the same reasoning; a drop counter is exposed so the loss is never silent.
- **`HandshakeRequest` flushes the TX queue before the reply is queued** — a correction forced by a real hardware failure, 2026-09-18, not a precaution. The drop-when-full rule above has one case where "everything already queued has been accepted" is the wrong instinct: the `Handshake` reply is the one frame the entire session depends on, and it must not lose its place to a backlog. That backlog is easy to accumulate, because **Pod cannot tell that a host went away**. USB raises no bus reset merely because a handle was closed, so a host that dies without sending `ServiceStopping` (a crash, a kill, a debugger stop) leaves the link `ACTIVE` and Pod keeps queueing intent frames into an endpoint nobody drains. Observed exactly that: the queue filled, the next `HandshakeRequest`'s reply was dropped, and the host waited for a `Handshake` that could never arrive. Flushing is also the right semantic independently — a `HandshakeRequest` *means* a new session, so the previous session's frames are stale by definition, the same reasoning the bus-reset path already used. A transfer already in flight is left to complete rather than aborted; one stale frame is cheaper than the complication.
- **The Data channel's OUT endpoint is armed even though nothing consumes it in v1** — bytes are accepted, discarded and the endpoint re-armed, so a host write completes predictably instead of hanging against an unarmed endpoint.
- **The MS OS 2.0 descriptor is still served with the stock vendor class compiled out.** `usbd.c` routes *every* `TUSB_REQ_TYPE_VENDOR` control request to the weak `tud_vendor_control_xfer_cb` at device level, before any class driver is consulted — so overriding that hook works regardless of `CFG_TUD_VENDOR`. Verified in source; it is not obvious and is easy to assume otherwise.
- **`tud_vendor_control_xfer_cb` must be implemented at all.** TinyUSB's default weak version stalls every vendor request, including Windows' fetch of the MS OS 2.0 set, which makes the descriptor bytes dead data. Match on `bRequest == <the value the BOS descriptor advertises>` and `wIndex == 7` (`MS_OS_20_DESCRIPTOR_INDEX`).
- **`TUD_VENDOR_DESCRIPTOR()` hardcodes Bulk endpoints**, so the interface and endpoint descriptor bytes are hand-written. (The stock vendor class itself is endpoint-type-agnostic — `vendord_open()` forwards whatever descriptor it parses to `usbd_edpt_open()` — so Interrupt semantics never needed a custom driver; four endpoints did.)
- **`tusb_init()`'s no-argument form does not compile against pico-sdk 2.3.1's TinyUSB** — it static-asserts that `CFG_TUSB_RHPORT0_MODE` is defined, which pico-sdk does not define. Use `tud_init(BOARD_TUD_RHPORT)`.
- Per-Pod USB serial number comes from the boot flash chip's 64-bit unique ID (`pico_get_unique_board_id_string()`, `pico_unique_id` SDK library), hex-formatted — cached at boot, no EEPROM or manual per-unit provisioning step. RP2350 itself has no unique per-chip silicon ID; the flash chip's ID is the practical source. Well inside `PodIdentityPolicy.MaxSerialLength` (126 UTF-16 code units).
- No WebUSB BOS platform capability — Auris needs native Windows WinUSB access, not a browser, so the BOS descriptor carries exactly one platform capability (MS OS 2.0). (`bcdUSB = 0x0210` is covered in §2.1; it is a hard requirement for BOS to be requested at all.)
- **`bcdDevice` is a fixed hardware revision, `0x0001`, not the firmware version** (decided 2026-10-01, `src/usb_descriptors.c`). From firmware 0.1 to 0.4 it was wrongly derived from the firmware's Major.Minor (`0x0001`–`0x0004`), on the assumption that a moving value keeps a changed descriptor set from inheriting Windows' cached verdict. That was never demonstrated: the 2026-09-17 composite test reused already-burnt IDs without trouble, and the 2026-09-18 template reproduced both the failure and the fix under one fixed `bcdDevice`. On the PC, nothing of ours reads it (the firmware version travels in `Handshake`). Windows uses it only for the `REV_` hardware ID, which selects nothing for a driverless device bound through `USB\MS_COMP_WINUSB`, and as part of the key for its per-model `usbflags` cache. So tracking the firmware gained nothing and cost a new hardware ID, a repeated device setup and a leftover `usbflags` entry on every minor release. It went back to `0x0001`, the value the first firmware shipped with; a Pod coming from 0.4 is set up by Windows once more, for the last time. Raise it only deliberately, for a real hardware revision; when a descriptor change meets a stale verdict during bring-up, clear the cache (`tools/clean-usb-cache.ps1` in the reference-implementation repo) instead.

### 2.5 The USB stack is genuinely, not just nominally, interrupt-driven — with one necessary exception

TinyUSB already splits ISR-level work (the hardware USB IRQ, `dcd_int_handler`, wired up automatically) from process-level work (`tud_task()`, which drains what the ISR queued) — this split exists because most USB operations aren't safe to run directly inside the ISR. The gotcha: most TinyUSB example code calls `tud_task()` in a tight, unconditional `while(true)` loop, which is polling-shaped even though the underlying hardware access is IRQ-driven — the CPU never rests. Core 0's real loop (§3.2) should instead have the USB ISR set a flag/signal a semaphore, sleep via `__wfe()` until woken, then call `tud_task()` exactly once per wake — genuinely event-driven end to end, consistent with root `CLAUDE.md` §4.1. LVGL's own render tick (§4) is the one acknowledged exception to "no periodic anything," and it's a different category of thing (a render clock, not a re-query of external state) — see §4.3.

### 2.6 Open, not yet decided

- Suspend-current USB compliance (bus-power spec requires a suspended device draw under ~2.5 mA unless self-powered; an active AMOLED panel + RP2350 likely can't hit that from a do-nothing `tud_suspend_cb`). Real product/compliance question, not picked here — options and tradeoffs in `docs/clipboard/pod-usb-stack.md`, "Open questions to discuss", and §8 below.
- ~~Composite vs. single interface~~ — **decided 2026-09-18**: single interface, four endpoints (§2.1). Both channels exist from day one; the Data pair is enumerated but carries no application logic in v1.
- Whether the shape-must-match-the-device rule (§2.1) is specific to the Windows build it was tested on — all of this has only ever been tested on one machine.

### 2.7 Link State, Availability Gating, and Injected Intent

Implemented and **hardware-confirmed 2026-09-19** against `tests/Auris.PodTestBench/`, except the service-down timeout, which is implemented and reasoned but whose *timeout* path has not yet been deliberately provoked (the bug it exposed, below, was found by accident). All three are Pod-side obligations that `src/Auris.Service/CLAUDE.md` already specified; none is new design, and this section records where each is met rather than re-deriving it (root `CLAUDE.md` §8). What was confirmed, and the trap the first attempt fell into, is at the end of this section.

**Link state** (`pod_state.h`) is `WAITING_HANDSHAKE` → `ACTIVE` → `REJECTED` / `SERVICE_UNAVAILABLE`. Only `ACTIVE` sends; every other state flushes the TX queue and goes quiet until a fresh `HandshakeRequest` re-arms it, which already flushes by §2.4's rule. `Unanswered` (§2.8) is **not** a member of this enum — the link is healthy there, it is the Pod's confidence in its own mirror that is not, so it is tracked separately and does not silence the Pod.

**Service-down detection** is `src/Auris.Service/CLAUDE.md` §16.5's lazy fallback, and §2.4's "Pod cannot tell that a host went away" is the *problem statement* it answers — read them together. Concretely: `auris_link.c` timestamps each frame as it goes in flight, and `control_link.c` moves to `SERVICE_UNAVAILABLE` when one has been outstanding for `SERVICE_STALL_TIMEOUT_MS` (1000 ms). When no host read is pending WinUSB posts no IN token, so the transfer never completes — that non-completion is the whole signal. Core 0 is woken at least every 500 ms by the watchdog nudge (§3.4), so no timer of its own is needed. §16.5's accepted trade applies unchanged: an untouched Pod cannot notice at all, because no periodic Service→Pod traffic exists anywhere in this design (root §4.1). Detection is guaranteed only at the next interaction. §16.5's *primary* mechanism, the bus events, is the next subsection.

**Bus events: suspend, resume, mount (built and hardware-confirmed 2026-10-02, firmware 0.5.0).** The Pod acts on TinyUSB's `tud_suspend_cb`, `tud_resume_cb`, `tud_mount_cb` and `tud_umount_cb`, all in `control_link.c`. What Windows does was measured first, with a Dev-build probe that counts each callback (`usb_bus_probe.h`, the Info page's USB bus card):

| On the PC | Bus events | Service afterwards |
|---|---|---|
| Device disabled in Device Manager | suspend | transport closed |
| … re-enabled | **mount**, with no resume and no unmount | new session, `HandshakeRequest` |
| PC sleep (S3) | suspend | frozen with the rest of the PC |
| … wake | **resume**, with no new mount | **the same session; sends nothing** |

The last row decides the design. Sleep freezes Service with its WinUSB handle open, so after wake it carries on as if no time had passed and never re-handshakes. A suspend therefore means "the host is not there right now", not "the session is over", and it is kept as a **`bus_suspended` flag beside the link state**, not as a link state: folding it into `SERVICE_UNAVAILABLE`, which only a `HandshakeRequest` leaves, would strand the Pod on "No service" after every wake.

- **Suspend**: the flag is set, the Pod is not controllable and shows the No-service view (§4.5). An open gesture is closed on the Pod's side and its residue swallowed, as on the other force-close paths, but **no `ChangeEnd` is sent**: nothing can be queued while the bus is suspended (`tud_ready()` is false). Service closes its side on `change-timeout-ms`, as for any lost `ChangeEnd`. The stall detector and the resync waits pause.
- **Resume**: the flag clears, the controls return on the same session with the same values, and the stall clock restarts — a frame in flight at the suspend could not complete while the PC slept, and charging that to the detector would read every wake as a dead Service.
- **A later mount** (re-enabled, or a port reset): a session boundary. The Pod returns to `WAITING_HANDSHAKE` and waits for the new session's handshake, which always follows. At boot the link is already waiting, so the first mount changes nothing.
- **Unmount**: the same boundary. Rare on a bus-powered device, which usually loses power with the host.

**Nothing is asked of Service on resume, deliberately.** Nothing on the PC runs in S3, so no volume, mute or device change can happen during the sleep; what changes at wake reaches the Pod through Service's normal events. Confirmed on hardware with a Logitech headset muted by its own switch during sleep: its driver re-read the headset after wake, Windows' mute changed, and the Pod followed through the normal `StateSync`. A `ResyncRequest` on resume would have returned the same values Windows already had (user's decision, 2026-10-02).

All three paths were confirmed on hardware 2026-10-02: disable shows "No service" at once and enable restores the controls after the handshake; sleep shows "No service" and wake restores the controls with no touch; a volume change from Windows right after wake reaches the Pod. This closes `src/Auris.Service/CLAUDE.md` §22.2 finding 5. Windows has not been seen to suspend the Pod on its own while the PC is awake (selective suspend is not requested by the descriptors); the long-idle check of that is still to run.

**Availability gating.** `StateSync`'s `Paired`/`AudioAvailable` flags are carried into Pod state and published to Core 1, not discarded. Intent is emitted only when *controllable*: link `ACTIVE`, flags received, and both bits set. Three consequences worth stating, because each was a live defect before this change:

- An orphaned or audio-absent Pod emits nothing, per `src/Auris.Service/CLAUDE.md` §6.2's `PairedAudioUnavailable` row ("must not be shown on the Pod's own screen or presented as live-controllable").
- "Not yet told" is a distinct state from "told we are orphaned". Between `Handshake` and the first `StateSync` the Pod has been told nothing, and must not default into either — previously it began emitting the moment the link came up, sending user intent before Service had said whether the Pod was even paired.
- `Paired` clear with `AudioAvailable` set is §6.5's unused combination and is treated as orphaned regardless; requiring both bits gives that for free.

`pod_state.c` deliberately has no single-field volume/mute setter. Those two fields only ever change because Service said so, which always arrives as a whole `StateSync`; a narrower setter is a way to write the mirror without confirmation, which is what root `CLAUDE.md` §5.1 forbids.

**Injected intent.** `SetVolume`/`SetMute` are the debug-injection pair (`src/Auris.Service/CLAUDE.md` §16.1) — "act as though the user just did this on the display", never new truth. They are routed Core 0 → Core 1 over their own ring and replayed through the *same* intent path real touch will use, producing a normal bracket whose value stays provisional until a `StateSync` confirms it. Synthesizing the bracket on Core 0 would be shorter and would test nothing: it would bypass the intent ring and, once LVGL exists, leave the widget unmoved. Injection is subject to the same controllable gate as any other intent — it is not a way around it. Because brackets on Core 1 are synchronous, an injection arriving during one runs only after it closes — the same constraint a real finger has, and what keeps the outbound frame sequence well-formed.

**Pod-side echo filtering, force-close, and `ResyncRequest`** (added 2026-09-19, hardware-confirmed the same day; bilateral, so `src/Auris.Service/CLAUDE.md` §16.6 carries the mirror and the reasoning about why suppression stops being load-bearing):

- A `StateSync` arriving while a bracket is open has its `Volume`/`Muted` **dropped** and its `Flags` **applied**. Service cannot close this window from its side — it decides to suppress on receiving `ChangeStart`, by which time a frame it dispatched a moment earlier is already on the wire — so the Pod enforces it rather than trusting it, which also covers a Service that echoes by mistake. The field split is the point: volume and mute would fight the gesture in progress and are superseded by the resync anyway, whereas the flags say whether the gesture has any live counterpart at all and must land immediately. This also removes the mid-gesture discard found in testing, where a late resync silently threw away a completed drag.
- **Availability lost mid-gesture force-closes the bracket**: Core 0 emits `ChangeEnd` itself and swallows Core 1's remaining deltas and its duplicate `ChangeEnd` until the next `ChangeStart`. Abandoning it instead would strand Service's bracket state machine until `change-timeout-ms` for a gesture already over.
- **`ResyncRequest`** (all three paths hardware-confirmed 2026-09-19 — fired-and-answered, fired-and-ignored, and cancelled by a new gesture; see `docs/clipboard/pod-duplex-test-plan.md`) is armed on `ChangeEnd` and disarmed by any inbound `StateSync` *or* by a new `ChangeStart` — a fresh gesture supersedes a pending request, since the answer would only land mid-bracket and be filtered out. The filter is the backstop for the race where the request went out microseconds before the gesture began; the two layers are deliberate. Asked once per arming, not repeatedly. (This bullet used to justify that with "an unanswered request is itself traffic that stalls, which §2.7's service-down detection already covers" — **disproven on hardware 2026-09-19**, see §2.8. What happens after an unanswered request is now a state of its own, not a gap left to the stall detector.) **The wait must exceed Service's `change-timeout-ms`** (default 1500 ms) — a lost `ChangeEnd` means Service only lifts suppression on that sliding timeout, and asking sooner would interrupt a Service that is correctly still quiet. That relationship is *not* computed anywhere and nothing enforces it (corrected 2026-09-21): the Pod holds no copy of `change-timeout-ms`, and Service does not derive this wait from it either — respecting the relationship is manual calibration, the developer's job (§9, `src/Auris.Service/CLAUDE.md` §18.2). The Pod's own value is 2000 ms, chosen by hand with Service's 1500 ms default in mind, and it is what the Pod runs on unless an override is deliberately saved for this unit on the PC and sent — normally never.

**A `HandshakeRequest` is a session boundary, including `ACTIVE` → `ACTIVE`** (added 2026-09-19 after Phase 6 testing; the defect it fixes was found on hardware, not by reading the code). The only realistic way one arrives mid-bracket is that the previous Service died, the Pod has not noticed yet (detection is lazy, above), and a new Service has introduced itself in the gap — so the gesture in flight was already being made against something that was not there, and its deltas were going nowhere. Nothing is worth carrying across. Three things follow, and none of them held before:

- **The bracket is closed and the residue swallowed** until the next `ChangeStart`, exactly as the availability-lost path does. Previously this was the one path in `control_link.c` that broke "no delta ever appears outside a bracket": four deltas and a `ChangeEnd` from the dead session landed in the new one, whose `ChangeStart` had never been sent.
- **No `ChangeEnd` is emitted**, which is the deliberate *opposite* of the availability-lost and `Unanswered` force-closes. Those close a bracket the same Service opened and would otherwise strand its state machine; here the new Service never saw the `ChangeStart`, so an unmatched `ChangeEnd` would be the same defect as the unmatched deltas, only tidier-looking. Same reasoning, different premise, different action.
- **`flags`/`flags_known` are reset.** `pod_state_set_link` used to skip this when the new state was already `ACTIVE`, which let the Pod carry the dead session's pairing into the new one and emit intent to a Service that had told it nothing yet — the exact thing the availability gate above exists to prevent, reached through the one door that bypassed it. Every call to `pod_state_set_link` is now treated as a session boundary. The cost is about a millisecond of not-controllable before the new `StateSync` lands.

One consequence the Pod **cannot** fix, deferred to Service: a frame already handed to the endpoint hardware when the old host died cannot be recalled. `auris_link_flush_tx` keeps the in-flight transfer by design, and TinyUSB's *device* stack has no abort API (only open/close/xfer/stall — and closing the IN endpoint to force it would reset the data toggle, making the host silently drop the next packet as a retransmission, which is strictly worse than one stale frame). So a new Service can receive one orphan frame ahead of the `Handshake`. The rule that makes it harmless is Service-side and is recorded in `src/Auris.Service/CLAUDE.md` §16.2: discard every inbound frame on a transport until that session's `Handshake` has arrived. **Implemented there 2026-09-21**, so nothing on this side is waiting on it any more.

**The state mirror is a mailbox, not a ring** (2026-09-19) — see §3.3. Injection keeps a ring because every one of those must be delivered; the mirror does not, because only its newest value has any meaning.

**Hardware results, 2026-09-19.** Mirror adoption both fields (next bracket starts from the fed value, not the Pod's own last position); **no echo** — nothing is emitted in response to a `StateSync`, which `src/Auris.Service/CLAUDE.md` §3.6 calls non-negotiable; the availability gate closing on `AudioAvailable` clear, staying closed on `Paired` clear, and reopening from the newly fed value; injection producing a well-formed bracket and resetting the idle cycle; and a **25-message `StateSync` burst** in which the final value wins, which is the case the old ring would have failed. Incidentally confirmed at the same time: because no `StateSync` ever confirms a bracket in this bench yet, mute never alternates and volume always restarts from the mirror — the Pod visibly discards its own last position, which is root `CLAUDE.md` §5.1 working rather than being assumed.

**What an unanswered `ResyncRequest` actually leaves behind (2026-09-19).** Confirmed against a bench that received the request and deliberately did not answer it — a Service still draining the pipe, so nothing stalls and §16.5's detection never fires. The Pod asks exactly once per `ChangeEnd`, never retries, and stays fully live: brackets well-formed, link `ACTIVE`, no silence. Its mirror then stays pinned at the last confirmed value indefinitely, so every gesture is silently reverted — six in a row with zero net effect. This is correct (there is no truth available to show, and inventing one is what root `CLAUDE.md` §5.1 forbids) and it has **no firmware remedy**; it is a UI obligation. Note it is *not* one of the five states that present as "the Pod stops emitting" — it is harder to notice than those, because from the host the Pod looks healthy. With the mid-gesture resync finding, that is two independent cases arguing the pending state needs a user-visible outcome (§4.5/§8).

**The trap the first attempt fell into, worth keeping.** The stall clock (above) originally kept running across a session boundary. `auris_link_flush_tx()` deliberately preserves the transfer already in flight, but that transfer belongs to the *previous* session and may have been stalled since the old host vanished; the first check after a new `HandshakeRequest` therefore charged the old session's silence to the new one and flushed the `Handshake` reply it had just queued. On hardware this looked like a Pod that answered a handshake with a stale `ChangeStart` and then went silent forever. It is the 2026-09-18 failure (§2.4) in new clothes — the handshake reply lost behind stale state — reached by a different route, which is the second time that specific thing has bitten. **Any new "is the host still there" signal must be reset by the flush, not merely consulted after it.** Note also that this was invisible to a clean-boot test: it needs a previous session to have died with a frame in flight.

### 2.8 The `Unanswered` State, and the Three Values Behind the Control

Decided with the user 2026-09-19 off the back of the hardware run in §2.7, and **implemented and hardware-confirmed the same day** — except the widget half (spinner, hidden controls), which waits on LVGL (§4). The firmware carries the state and the flag the widget layer will read. **Note since the simulator's removal (§3.2)**: the retry path had no real driver even then — retries are touch-driven with no timer, and the simulator's periodic tap stood in for a finger. With it gone, nothing retries, so `UNANSWERED` is exited only by a `StateSync` arriving on its own. That is exactly what §2.8 specifies; it simply has no second exit until touch exists.

**The problem it answers.** A Service that is alive and reading the pipe but never answers stalls nothing, so §16.5's detection cannot see it (the correction is recorded in `src/Auris.Service/CLAUDE.md` §16.6). Measured on hardware: six consecutive gestures, each silently reverted, the Pod looking perfectly healthy from the host throughout. It has no firmware remedy — there is no truth available to display, and inventing one is what root `CLAUDE.md` §5.1 forbids — so the obligation is to **stop pretending**, visibly, rather than to guess.

#### Three values, not two

The mirror was doing two jobs — "what Service last confirmed" and "what to draw" — and that conflation is what produced the observed flick: the slider snapping back to the confirmed value at the first tick after `ChangeEnd`, then jumping forward again when the resync landed.

| Value | Written by | Meaning |
|---|---|---|
| **Confirmed** | inbound `StateSync` only | Service's truth. The mirror, unchanged from today. |
| **Provisional** | `ChangeEnd` | What the user last asked for, not yet confirmed. Cleared by any `StateSync`. |
| **Displayed** | derived | What the widget shows, and **where the next gesture starts**. The finger owns it during a gesture; otherwise it is the provisional value if one is pending, else the confirmed one. |

§5.1 is intact because nothing claims the provisional value is true — it is a display and an interaction base, and any `StateSync` overrides it immediately. The rule the user set: **between `ChangeEnd` and the answer, the control stays exactly where they left it.** Grab the slider again before the answer arrives and it moves from where it graphically is, not from the last confirmed value. Invalidating the control, or showing anything is wrong, happens only *after* the Pod has given Service its chance to answer — never as the opening move.

#### The state

`Unanswered` is entered when a `ResyncRequest` reaches its deadline with no reply, and is left **only** on an inbound `StateSync`. It is deliberately *not* `SERVICE_UNAVAILABLE`: that state means "stop emitting, wait for a handshake," whereas here the link demonstrably works — frames complete — and going quiet would discard the cheapest recovery available. Overloading it would also make two genuinely different situations indistinguishable, which is the failure mode this whole campaign exists to avoid.

While in it:

- **The normal controls are hidden.** Not dimmed — hidden. The Pod does not know the values any more, so there is nothing honest to draw.
- **A centred spinner, roughly ¼ of the screen diameter**, stands in for them, with a fullscreen invisible touch target over it. Touch is independent of what is drawn: any touch anywhere fires one `ResyncRequest`.
- **No intent brackets are emitted** — a touch produces a bare `ResyncRequest`, never a `ChangeStart`/delta/`ChangeEnd`. There is nothing to edit from.
- **The second request fires on entry**, immediately. The remaining ones are touch-driven.

#### Both waits are keyed on delivery, not on a worst case

The first implementation waited 2000 ms for the resync and 1500 ms for the answer, which put the
spinner 3.5 s after a silent gesture — seconds-long timeouts in a path that a healthy Service
answers in about 1 ms. The seconds came from one assumption: that the `ChangeEnd` might never have
reached Service, in which case Service says nothing until its own `change-timeout-ms` elapses.

That assumption is testable rather than something to budget for. A completed transfer means the
host took the bytes — a host with no read pending gets no IN token, so the transfer never
completes at all — and `auris_link_tx_pending()` exposes it. So each wait now waits for the queue
to drain and *then* starts a short grace (`resync_grace_ms`, 400 ms since 2026-09-25 — it was
250 ms until one sound card proved slower than the rest to report a change and the Pod flashed
`Unanswered` on it; the figures measured below are from the 250 ms build):

| case | wait |
|---|---|
| `ChangeEnd` delivered | drain, then the grace — Service has it and owes a resync now |
| `ResyncRequest` delivered | drain, then the grace — Service answers a direct question unconditionally, bracket or not |
| frame still queued | nothing is owed yet; the clock has not started |
| frame never delivered | not this code's problem — the stall detector (§2.7) reaches its own verdict |
| `ChangeEnd` dropped by our own TX queue (§2.4) | the long `resync_timeout_ms`, the one case where Service really is waiting on `change-timeout-ms` |

Measured after the change: request at `ChangeEnd` +251 ms, `UNANSWERED` at +251 ms again — **502 ms
end to end against 3.5 s**.

Two consequences worth stating. First, `UNANSWERED` and `SERVICE_UNAVAILABLE` can no longer be
confused by choosing two timeout values badly, because the grace cannot start on an undelivered
frame — the distinction is structural now, not numeric, which is why the ordering rule that used
to live in `tunables.h` is gone. Second, **the paired-setting coupling in §9 narrows to the
queue-drop row**: on the normal path the Pod no longer needs Service's `change-timeout-ms` to be
related to its own wait at all.

#### A new `ChangeEnd` must not restart an outstanding question

`ChangeEnd` originally re-armed unconditionally, which meant each new gesture discarded a question
already in flight and started the clock again. Found on hardware: a question due at 8.8 s was
pushed to 12.0 s by one intervening bracket, and only landed because a long bracket happened to
outlast the wait. That is the same "a user who keeps adjusting never learns" failure that exempting
`ChangeStart` was meant to prevent, arriving through `ChangeEnd` instead — so an outstanding
`WAIT_ANSWER` now keeps its own deadline. Nothing is lost by not re-arming: the answer is a
`StateSync` carrying the settled value, which confirms the newer gesture too.

Who cancels what, which is the whole reason the two waits are separate phases:

| event | wait for Service's resync | wait for the answer to a direct question |
|---|---|---|
| new `ChangeStart` | **cancelled** — Service is correctly quiet during a bracket | keeps elapsing |
| new `ChangeEnd` | (re)armed | keeps elapsing |
| inbound `StateSync` | cancelled | cancelled |

A `StateSync` that lands mid-bracket is used **only as proof that the link answers**: its flags are
applied, its volume and mute are filtered (§2.7), and that proof is what disarms the question.
Values are confirmed by the next `ChangeEnd`'s resync. With the delivery-keyed timing the whole
verdict now lands well inside a normal gesture gap, so this rule is rarely reached — but it is what
makes the failure chain terminate rather than defer.

#### Why the retry cadence is this and not a timer

A timed heartbeat was considered and rejected: §16.5 already accepts, as a deliberate principle, that **state is only guaranteed fresh at the moment of the next interaction** — an untouched Pod cannot notice a dead Service at all, by design. A periodic "are you there yet" for this one anomaly would contradict that everywhere else holds, to cover a case where nobody is looking at the device. Touch-driven retries are the same principle applied to recovery, and they cost no timer and no protocol.

The immediate second request has a specific job beyond being a third attempt: **the first request may never have reached the wire at all.** `send_frame` drops the *newest* frame on a full TX queue (§2.4), so a full queue silently eats the `ResyncRequest` and the Pod would enter `Unanswered` without having asked anyone anything. Firing again at once covers exactly that, since the queue has usually drained by then. The matching firmware fix: **`check_resync_due` must honour `send_frame`'s result and not disarm when the send failed** — today it disarms unconditionally, which is a silent hole in the one path whose whole job is recovering from silence.

**Hardware results, 2026-09-19.** Entry: request at `ChangeEnd` +251 ms, `UNANSWERED` +251 ms later, second request in the same millisecond, then only touch-driven requests at exactly 5 s and **no brackets at all**. Holding the user's value: with nothing ever confirmed, a later bracket resumed from 4800 — the previous gesture's endpoint plus one step — where the old firmware restarted from the confirmed 0 every time. Force-close, re-confirmed under the delivery-keyed timing: a 12-step drag opened 300 ms after an unconfirmed `ChangeEnd` was cut short after its *first* delta by a `ChangeEnd` the Pod emitted itself, at exactly +502 ms, with request #2 in the following millisecond. Core 1 went on running that drag for another 4.7 s, producing ~11 more deltas and its own `ChangeEnd` — **every one swallowed**, so the wire carried exactly one `ChangeEnd` for that bracket and no delta after it. That is a far harder test of the swallow rule than the run that produced it. (Core 1 only noticed the state change when its synchronous drag returned, so its retry taps began late; a real LVGL UI is not synchronous and would drop the controls immediately. Simulator artifact, not state machine.) Recovery: with Service answering again, the *next touch* was answered, `UNANSWERED` cleared, brackets resumed after one idle gap, and volume continued from the confirmed value with no lingering state.

The user's reasoning for entering the state on the *first* miss, recorded because it is the part most likely to be second-guessed later: a missed answer is already a compound failure — the automatic post-`ChangeEnd` resync did not arrive *and* the direct question went unanswered — and since Service sends its authoritative `StateSync` on the `change-timeout-ms` close too (`src/Auris.Service/CLAUDE.md` §3.6), even the lost-`ChangeEnd` path had its own chance to recover first. Waiting for a second miss would buy nothing except a longer period of showing the user a value the Pod has no reason to trust.

## 3. Multicore Architecture & Cross-Core Interop

Core split proposed 2026-09-15, built close to verbatim and **hardware-confirmed 2026-09-16** (`tools/debug/pod-multicore-bench/`, since deleted, findings captured here and in `docs/clipboard/pod-multicore-interop.md`). No vendor precedent exists for any of this — WaveShare's own demo firmware never launches Core 1.

### 3.1 Hardware facts this is built on

- RP2350: dual Cortex-M33 @ 150 MHz (build-time choice over the Hazard3 RISC-V option — TinyUSB/LVGL/the vendor BSP all assume Arm). 520 KB SRAM in 10 independently arbitrated banks — but only two of them are independently *addressable*, and no buffer can be placed in a bank of its own (§6.3). No PSRAM. This is the entire budget for both cores' stacks, LVGL's heap, USB buffers, display buffers, and all protocol state (see §6.4).
- Cross-core primitives, by use: **SIO mailbox FIFO** (2× hardware FIFO, one per direction) for rare control-plane messages only (boot rendezvous, liveness pings) — not the steady-state transport, since it's one shared resource per direction; **hardware spinlocks** (32) for anything both cores touch directly; **hardware doorbells** (RP2350-only, 8 available) as the wake signal for the steady-state ring buffers below — lets the receiving core `__wfe()`-sleep between doorbells instead of spinning, keeping cross-core signaling event-driven per root `CLAUDE.md` §4.1.
- No data cache on SRAM access for the M33 here, so both cores see uniform-latency SRAM — no cache-coherency design problem, just the ordinary two-masters-one-memory race conditions.

### 3.2 The split: Core 0 = I/O, Core 1 = Render

**Core 0 ("I/O core")**: TinyUSB device stack (`tud_task()` + all `tud_*` calls, per the sleep-until-signaled loop in §2.5), the control-channel protocol state machine (`Handshake`/`StateSync`/`ChangeStart`/delta/`ChangeEnd`), and the single local *mirror* of Service's last-confirmed state — a read cache the renderer draws from, never an independent source of truth (root `CLAUDE.md` §4.2/§5.1).

**Core 1 ("Render core")**: LVGL entirely — tick, `lv_timer_handler()`, every `lv_*` call — plus the FT6146 touch driver and all touch interpretation (§5), and the QSPI/PIO/DMA flush pipeline (§4).

Why this split, not the reverse: LVGL is not thread-safe — every `lv_*` call must happen from exactly one core, a hard constraint. Software rasterization has variable per-frame cost; pairing the more variable-latency workload with USB risks jitter on exactly what users perceive as "does mute respond instantly." A hang or bug in the much larger UI/graphics surface also can't reach into USB/protocol code this way — a discipline argument (RP2350 has no MMU-grade cross-core isolation, TrustZone is a security boundary not a robustness one), not a hard guarantee, worth stating plainly.

**What Core 1 actually contains today (2026-09-19)**: `src/core1/core1_main.c` — the debug screen's tick (§4.9), the watchdog liveness beat (§3.4), and the injection replay (§2.7). The self-driving interaction simulator that occupied this core through bring-up and the whole duplex campaign was removed once that campaign closed, deliberately leaving the core clear rather than letting a fabricated gesture source compete with the real one. One property of the removed code the UI must reproduce, learned on hardware: **a gesture cannot be a routine that blocks for its duration** — the simulator's drags were synchronous sleeps, and a 4.9 s one rebooted the Pod, because the watchdog cannot distinguish a core asleep in a long routine from a wedged one. Event-shaped LVGL and touch handling satisfy this by construction; anything that blocks must beat while it runs.

Touch belongs entirely on Core 1, not split to Core 0 — this was an explicit self-correction during the original brainstorm, worth keeping since it's a real trap: LVGL's `indev.read_cb` must run on whichever core owns LVGL. Core 0 doesn't need raw `(x, y)` at all, it needs the *semantic* result (`ChangeStart`/delta/`ChangeEnd`), which LVGL's own widget event callbacks already produce on Core 1.

### 3.3 Cross-core data flow

- **Core 0 → Core 1** (Service-confirmed state to render): a **single-slot, latest-wins mailbox** (`ipc/state_mailbox.c`), not a ring — changed 2026-09-19, having originally been the same SPSC ring shape as the others. Seqlock: the writer bumps a counter odd/even around the value, the reader retries until it sees one even value on both sides, so a reader never observes half of two publishes and the writer — Core 0's USB path — never blocks.

  Why this is not a ring. Only the newest snapshot has any value; older unconsumed ones are noise. Queued, a burst of `StateSync` messages longer than the ring is deep overflows — and Core 1 drains only on its tick, not at all while a bracket is running, so that is reachable from an ordinary Windows mixer drag. Dropping the *newest* on overflow then discards the final, correct snapshot and leaves the mirror permanently wrong, with nothing left to correct it: the "a fresher one will follow anyway" reasoning holds mid-burst and fails exactly at the end of one. Drop-oldest is the right policy for this data but **cannot be implemented in this ring**: `tail` belongs to the consumer alone and `event_ring_pop` copies the slot before advancing it, so a producer reclaiming the oldest slot could overwrite a copy already in progress. A mailbox removes the question rather than answering it — no capacity, so no overflow policy to get wrong.

- **Core 0 → Core 1** (injected intent, §2.7): keeps a ring, because every injection must be delivered rather than coalesced. Core 0 rings a doorbell after pushing.
- **Core 1 → Core 0** (user intent: `ChangeStart`/delta/`ChangeEnd`): symmetric SPSC ring the other direction + doorbell. This path's latency matters more for "feels instant" than render latency does — it's what turns into a USB Interrupt OUT frame.
- SIO FIFO reserved for rare control-plane use only: initial `multicore_launch_core1` rendezvous, a "core1 alive" liveness ping (§3.4).
- Ring overflow/backpressure policy is still open (§3.5) — the light interactive load tested so far (~10 touch-drag gestures) never filled the 16-entry ring, so this remains genuinely untested, not just theoretically fine.

### 3.4 Boot, stack safety, watchdog

- Core 0 boots, does clock/peripheral init, `multicore_launch_core1(...)`, then `tud_init()` and its event loop. Core 1 does display/touch/LVGL init and enters the tick loop.
- **Core 1's stack is 4 KB, set in `CMakeLists.txt` (`PICO_CORE1_STACK_SIZE`), since 2026-10-01.** Until then it was the SDK's 2 KB default, which this bullet already warned against and nothing acted on, for all of LVGL, the UI and touch. It ran out on hardware: a USB bus card added to the Info page (§6.6) took that page's once-a-second refresh past 2 KB, and the Pod rebooted every time the page was closed. **The guard is already there, and it is not the MPU**: on an Armv8-M core the SDK writes the stack's bottom into `MSPLIM` when Core 1 starts (`runtime_init_stack_guard.c`), so an overrun faults at once instead of corrupting memory. **A faulted core stops beating, so a stack overflow on Core 1 shows up as a *watchdog* reset**, which is where to look first when the Info page says Watchdog. 4 KB is the whole `SCRATCH_X` bank the stack already lived in, so the change costs no RAM. Dev builds fill the stack with a known word before Core 1 launches and the Info page's Memory card shows the deepest point reached (amber past 75%). If real use comes close to 4 KB, the next step is a larger stack in main RAM (`multicore_launch_core1_with_stack`), sized from that measured figure. Core 0's stack is still the SDK's 2 KB in `SCRATCH_Y`; it runs no LVGL, but it has not been measured either.
- RP2350 has **one shared hardware watchdog**, not one per core — a naive pet from Core 0 alone would mask a Core 1 hang. Pattern: each core writes its own liveness counter every loop iteration; the watchdog pet only fires if *both* counters have advanced since the last check.
- **Consequence, learned the hard way on hardware 2026-09-19: any long synchronous work must keep its counter advancing, or it is indistinguishable from a hang.** A test build whose simulated drag slept 4.9 s inside one routine rebooted the Pod mid-gesture, about 3 s in — the watchdog behaving exactly as specified, since a core asleep in a long routine and a wedged one look identical from outside. The fix belongs in the long routine (sleep in slices, beat each slice), not in the watchdog. A resulting reboot is cheap to recover from at the protocol level — it's just a fresh USB re-enumeration + `Handshake` (root `CLAUDE.md` §5.6 already handles this), so "reboot and resync" is the deliberate recovery story rather than trying to recover a wedged core in place.

- **The flash-write path was the next case this bit, and it was answered by granularity rather than by slicing (2026-09-20, §9.3).** A parked core advances no counter, so a write holding the lockout across a whole multi-sector payload would reboot the Pod exactly as the 4.9 s sleep did. `storage/flash_raw.c` therefore exposes **one sector per lock acquisition** and nothing larger: between sectors both cores run normally, Core 1 renders and beats, and the watchdog is never asked to look away for longer than a single erase. A multi-sector write is a sequence of those calls. **This is a property to preserve, not an implementation detail** — hoisting the lock outside such a loop for speed would reintroduce the failure.

- **Window and nudge: 1500 ms / 250 ms, both derived (2026-09-20).** The window is set by the longest *legitimate* blocking operation plus margin — today one flash commit, **measured at 54 ms** over 2048 consecutive commits on hardware, against a specified worst case in the hundreds of ms. **Do not tighten it on the strength of that 54 ms**: it is a *mean*, and a watchdog is about the tail — one slow sector is all it takes. The window is justified by clearing the part's *spec* maximum ~3.75×, not by the average being small. Tightening would need a measured max-per-commit, which nothing records yet. The sweep produced **zero watchdog reboots**, confirming the granularity rule above holds under ~4000 consecutive lock acquisitions rather than merely once. Before flash existed, nothing in the firmware legitimately blocked for more than a few milliseconds, so earlier values had nothing to be derived from and were only ever "high enough to stay out of the way". The nudge ratio is worth defending independently of the window: the nudge exists solely to wake Core 0's `__wfe()` so the pet happens when nothing else is going on, and at three chances per window one late timer becomes a reboot with no fault behind it — six is the margin. Full derivation, including which figure is unverified and what that constrains, sits in `watchdog.c` beside the constants; §9 deliberately keeps these out of the tunables file as a safety mechanism rather than a preference.

### 3.5 Hardware-confirmed (2026-09-16) and what's still open

**Confirmed working**, under real interactive load (~10 touch-drag gestures over ~90s, continuous USB traffic) and two follow-up synthetic-load tests:

- The Core 0/Core 1 split holds in practice — no cross-talk or corruption observed; Core 0 never touched `lv_*`, Core 1 never touched TinyUSB/stdio.
- SPSC ring buffers + doorbells work correctly both directions, no loss or reordering observed under the tested load.
- SIO FIFO boot rendezvous worked with no observed race across multiple flash/reset cycles.
- Core 0/USB genuinely doesn't notice Core 1 being busy: `STRESS 800` (synthetic Core 1 load) — worst-case Core 0 `PING` round trip **0.5 ms**.
- Isolation holds under a real wedge, not just heavy load: `HANG 150` (Core 1 fully frozen, under the watchdog window) — Core 0 answered a `PING` in **0.0 ms** while Core 1 was still frozen.
- The full watchdog chain is hardware-confirmed end to end: `HANG 600` (over the window) — USB dropped ~503 ms after the ack, board reset, reboot banner read `BOOT reason=watchdog core1_ready=1`.

  **The window was 500 ms when these two ran**, which is what makes 150/600 the right side of it and explains the ~503 ms drop. It was later raised to 3000 ms, and is **1500 ms since 2026-09-20** (§3.4). The results stand — what they establish is that the dual-liveness chain fires end to end and that Core 0 survives a wedged Core 1, neither of which depends on the number — but the figures are a record of that day's build, not the current setting. Anything re-run against today's firmware needs its hang durations rescaled.
- Reboot-and-resync is the correct mental model, with one caveat specific to this throwaway bench (not the real Pod): after the watchdog reboot, the test arc reset to its hardcoded initial value rather than restoring prior state, because the bench has no Service-equivalent to resync *to*. The real Pod's `Handshake` → `StateSync` flow (root `CLAUDE.md` §5.6) exists specifically to restore actual last-known-good state after a reconnect — the bench's gap doesn't apply to real firmware.

**Still open, not attempted in any hardware test yet**:

- Ring buffer overflow policy (drop oldest? drop newest? assert?) under genuinely heavy load — the interactive sessions tested never filled the 16-entry ring. **Narrowed 2026-09-19**: the state mirror no longer has this question at all, having become a mailbox (§3.3). What remains open is the two genuine queues — the Core 1 → Core 0 intent ring and the Core 0 → Core 1 injection ring — where every event is meant to be delivered and coalescing is not available as an answer. Both still drop the newest; that matches the TX queue's decided policy (§2.4) and for the same reason (a dropped `ChangeStart` is worse than a dropped delta), but it is inherited rather than tested.

  **What the intent ring's depth is actually bounded by** (settled with the user 2026-09-19, after the simulator's removal): not how many frames a gesture produces in total, but **how many are pushed in one unbroken run before Core 0 pops any**. Deltas spread across tens of milliseconds of touch events never accumulate, because Core 0 drains in microseconds; only frames emitted from the *same* Core 1 iteration can stack. That gives three shapes and a ceiling of 3 — drag start (`ChangeStart` + first delta in one touch-down), drag end (last delta + `ChangeEnd` in one touch-up), and the whole-bracket-in-one-event cases: a mute press, or a replayed injection. Expect the ring to oscillate 0–3. Hardware agrees: it read `P1` throughout the campaign, when the simulator spaced its pushes 100 ms apart, and `P3` immediately after injections began emitting their bracket back-to-back — the ceiling did not change, it simply became reachable.

  The one path that can exceed it: Core 1 drains the *whole* inject ring in a single tick and each injection expands to three pushes, so *n* injections arriving together become 3*n* in one run — five within one tick would put 15 in a 16-slot ring. Real Service does not stream injections (they are debug operations), so this is the pathological-host case, and it is now self-reporting rather than silent: `P` and `D` on row 9 (§4.9) say if it ever happens. Note also that Core 0 pops *concurrently* rather than waiting for Core 1 to finish — `P3` means Core 0's first pop came after the third push, not that it was idle for the bracket — so even a 3*n* burst is being drained while it is produced.

  **A second such path since 2026-09-25: the touch queue** (§4.11, `lv_port.c`). Touch samples taken during a slow frame are replayed to LVGL in one burst, so an arc drag across a heavy redraw can push several `VolumeDelta`s in a single run, at most one per whole percent the finger covered. It is bounded by the drag's own travel and drained concurrently like the case above, so it is not treated as a risk. But the ceiling of 3 above no longer strictly holds for gestures either.

  **Measured 2026-09-19 (duplex campaign Phase 5), and the answer moves the question elsewhere.** Under a load build (gap 0, 24-step drags at 5 ms, external feed at 5 ms — ~170× the baseline gesture rate, beyond what a finger can produce) the intent ring's high-water mark over a 271 s saturated run was **1 slot of 16**, and the injection ring's was 0. Not "no overflow seen": a measured 16× margin under an unreachable load. The reason is structural — Core 0 drains an intent into the TX queue faster than Core 1 can produce the next, so depth never accumulates in the ring and congestion moves downstream. **Backpressure lands in the TX queue, not in these rings**, and the queue is where every drop of the whole campaign actually happened (§2.4). So the intent ring's policy is close to theoretical and the TX queue's is the one with consequences. Two caveats kept deliberately: the peak is read from the producer's side, so it can understate but never overstate; and the injection ring's 0 is *untested*, not proven, since injections only come from manual bench commands and none were sent. Instrumentation added for this: `peak_used` and a **saturating** `push_dropped` inside `event_ring_push` — before it, a refused push was counted nowhere, since every call site discards the return value.
- ~~Exact MPU stack-guard mechanism/API.~~ — **answered 2026-10-01** (§3.4): the SDK already guards each core's stack with `MSPLIM`, not the MPU. What was missing was a stack big enough for Core 1.
- Whether Core-0-hang detection needs an independent backstop beyond the dual-liveness watchdog check (Core 0 hanging arguably matters more — it drops USB entirely).
- RP2350 dual-core SWD debugging differs from RP2040 (dual-core-aware OpenOCD/probe-rs support, a debug mux) — not yet confirmed for this toolchain. No SWD probe or UART wiring exists on this bench (user's call, revisit only if bring-up gets stuck); `pico_stdio_usb`'s CDC path was the debug-logging mechanism for throwaway bricks only and isn't available to real Pod firmware (no CDC in the real vendor-class-only descriptor set, §2) — UART or RTT is the real plan, not yet built.

### 3.6 Host-side gotcha worth keeping (not firmware-side)

A plain .NET `System.IO.Ports.SerialPort` (not `pyserial`) needs `DtrEnable`/`RtsEnable` asserted before writes to a `pico_stdio_usb` CDC port succeed — without them, writes silently block until `WriteTimeout` and throw, which looks exactly like a firmware hang but isn't one. Relevant only to CDC-based debug bricks, not the real Pod's vendor-class-only descriptor set, but worth remembering if a future debug tool hits it.

## 4. Display Rendering

Brainstormed 2026-09-15, with the tearing question fully investigated and resolved on real hardware 2026-09-16. Full detail and worked numbers: `docs/clipboard/pod-display-rendering.md`.

### 4.1 Hardware ground truth

- Panel: CO5300 round AMOLED, 466×466, RGB565.
- Bus: not a hardware QSPI peripheral — a PIO state machine bit-bangs 4-bit-wide QSPI, DMA-fed, with a DMA-IRQ1 completion callback. The vendor's own flush call is already fire-and-forget (kicks DMA, returns immediately) — matches LVGL's expected async-flush model already, nothing to redesign there.
- Bus rate ≈75 MB/s at the vendor's own PIO clock target → a full 466×466×16bpp frame (434,312 bytes) takes ≈5.8 ms, comfortably inside a 16.6 ms (60 fps) budget. **This means the bus is not the bottleneck** — SRAM budget and CPU-side rasterization time are, which should drive buffer-size decisions, not bus throughput.
- I2C (touch) at 100 kHz standard mode — not a real constraint since touch is IRQ-gated, not polled (§5.1).

### 4.2 Buffer strategy: partial, double-buffered — not full-framebuffer

WaveShare's raw demo allocates one static full-screen buffer (434 KB of 520 KB total SRAM) — a "does the panel light up" test, not a pattern to copy for a product also running TinyUSB and a second core. The vendor's own LVGL port already demonstrates, and Pod should start from, **partial-render, double-buffered**: two buffers of ~54 KB each (≈108.6 KB total, the vendor's 1/8-screen-height default), LVGL rasterizing into one while DMA flushes the other. Per the bus math above, this makes DMA transfer time fully hideable behind the next band's render — the effective frame time becomes "however long the CPU takes to rasterize the dirty region," not bus-bound at all. Band height (1/8 vendor default, LVGL v9 docs recommend ≥1/10) is a real tuning knob to measure on hardware once real UI/animation load exists, not something to fix on paper — target keeping total buffer budget under ~60–80 KB combined, leaving headroom in the ~86 KB "everything else" pool a full-frame approach would consume entirely.

"Only send a frame when something changed" is already true, not a gap to close: `lv_timer_handler()` only rasterizes/flushes when its invalidated-area list is non-empty; the only unconditionally-periodic thing is the 1 ms tick counter (`lv_tick_inc`), which is genuinely cheap.

### 4.3 Tearing — resolved as a UI-design constraint, not fixable in the rendering pipeline

**Root cause, confirmed from vendor source before any hardware existed to test it**: the panel's own init sequence explicitly enables MIPI DCS Tearing-Effect output (register `0x35`/TEON, mode 3 — one ~35 µs pulse per frame in V-blank, per `AMOLED Display datasheet.pdf`), but the reference firmware never wires up a GPIO to read it — a real synchronization gap, not theoretical.

**Confirmed on real hardware, 2026-09-15/16**: dragging a demo slider horizontally produced clearly visible tearing. GPIO 18 (the one unexplained pin in the BSP's pin table) was probed directly as a candidate TE line — **zero edges, ever**, over many seconds of confirmed-live rendering — a clean negative, not physically connected to TE on this board.

**Mitigations tried and found NOT to meaningfully help a full-height animated test element**: TE-gated flush (moot given GPIO 18's result — every wait timed out); smaller partial-flush buffers (1/8 → 1/16, no visible change); delta-coalescing/cadence-matching to the panel's datasheet-confirmed 60 Hz native refresh rate (changed the tear's *appearance* — smear → a slowly-drifting single row — but not whether it occurs). **Conclusion: no parameter tuning fixes tearing without a real TE signal, and this board doesn't expose a usable one on the pin investigated.**

**The actionable outcome is a real UI/content-design constraint, hardware-confirmed, not a preference**: keep every widget's animated/changing region small enough to plausibly fit inside a single partial-flush band. A full-height/full-width sweeping animated element invalidates most bands every frame regardless of buffer size or update-rate tuning — there's no quiet moment for such content. A central mute icon toggling and an arc slider's changed segment are both naturally small/localized already (§4.5), which is the main reason this specific UI is expected to avoid the problem largely by construction — any future widget that sweeps, scrolls, or animates across most of the panel should be treated as a real tearing risk until proven otherwise on hardware, not just a performance question.

One concrete, load-bearing hardware constraint from the vendor port: flush rectangles must snap to even x1/y1, odd x2/y2 (2-pixel alignment) — a real CO5300 write-window addressing requirement, not arbitrary LVGL boilerplate; any custom rounder/partial-refresh logic must preserve it.

### 4.4 LVGL version: v8 for v1

**Decided 2026-09-20**, having stood as a leaning since 2026-09-15. LVGL **8.4.0** — the final v8 release — vendored at `lib/lvgl/` (provenance and what was trimmed: `lib/lvgl/README.auris.md`). Integration is §4.10.

Both of v9's headline advantages are ruled out by decisions already made here: **parallel software draw units** need a second core to rasterize, which §3.2's I/O-core-stays-USB-only split forbids, and **vector graphics** (`lv_vector`/ThorVG) would remove the can't-scale-a-glyph constraint §4.6 accepts — the one v9 feature that touches this UI — at a flash and RAM cost out of proportion to a constraint that took ten minutes to design around.

**One correction to the reasoning this section used to carry.** It said v8 was "proven with this exact BSP". That was about the *vendor's* LVGL port, which Auris Pod does not use: `src/display/` is ours, with three deliberate departures from the vendor BSP (§4.9). So the port risk of v9 was always lower than that sentence implied. The honest reasons to stay are narrower — far more community material to check an unfamiliar API against, and it is what was already vendored.

**And the real argument for v9 is one neither side raised at the time: v8 is end-of-life upstream.** This is deferred cost, not avoided cost. The port is cheaper once the widget tree exists and the display layer has proven its abstraction than now, while the board's UI behaviour is still being learned. What keeps that option cheap is a discipline rather than a plan: **every `lv_*` call that concerns the display or the input device lives in `src/ui/lv_port.c` and nowhere else**, so a v9 port touches that file and the widgets, never `display/` or `touch/` beneath them.

### 4.5 Round-display layout and widget design

- ~21.5% of the bounding square is outside the physical circle — pure waste if content is drawn there. For this UI specifically (central mute icon + surrounding arc), there's no content in the corners by construction if the background is solid, so this is expected to be a non-issue rather than something the rendering pipeline needs to solve — and on AMOLED, "wasted" background at true black (`0x0000`) costs near-zero power, since AMOLED sub-pixels are literally off at black.
- Text/labels placed away from vertical center get cut off fast on this round panel — usable chord width shrinks from the full 466 px at center to only ~130–150 px near the top/bottom edge. Any off-center label needs to budget for chord width, not panel diameter.
- Mute toggle: central icon/button, worth a custom draw callback rather than a generic themed button (most frequently-interacted element).
- Volume: `lv_arc` around the mute toggle — the natural LVGL match for a round display, and its built-in knob-dragging maps directly onto `ChangeStart` (press) → delta (value changed) → `ChangeEnd` (release), which is also exactly where the Core 1→Core 0 semantic event ring (§3.3) should hook in.
- **Pending-state visualization — decided 2026-09-19, specified in §2.8.** The shape: while a change is pending, the control simply stays where the user left it and shows no indicator at all (the healthy window is ~1 ms on hardware — an indicator keyed on "pending" would flash on every gesture and mean nothing). The arc's value during that window is the *provisional* value, and it is also where the next gesture starts. Only once a `ResyncRequest` has gone unanswered does the display change, and then it changes completely: controls hidden, spinner, `Unanswered`. Two hardware findings drove this rather than taste — a late resync silently discarding a completed drag, and an unanswered request leaving every gesture reverted while the Pod looked healthy from the host.
- **Widget consequence of the spinner's size.** At ~¼ of the 466 px diameter it is ~116 px, so it straddles two of the eight partial-flush bands rather than sitting inside one (§4.3). That is close to the best case available for an animated element and nothing else is drawn in this state, but expect an occasional tear at the one band boundary it crosses — known in advance, cosmetically harmless in an error state, and not a bug to re-investigate. A full-diameter ring around the arc would not have been viable at all.
- **No controllable state, no controls — decided 2026-09-19.** Whenever there is nothing to control, the audio controls are not shown disabled, greyed or stale: they are **replaced** by something that states the situation — the spinner for `Unanswered` (§2.8), and an icon for each of the others (no pairing, audio endpoint absent, no Service, incompatible firmware). This generalises what §2.8 already decided for one state into the rule for all of them.

  The reasoning is not cosmetic. Removing the control **opts the user out of producing intent that has no counterpart**, at the only place where a person can be stopped — before the gesture starts. Everything downstream is then a backstop rather than the mechanism: Core 1 stops producing, and Core 0's swallow rule (§2.7) only has to cover what was already in flight when the state changed. A disabled-looking control invites the tap that all of that machinery then has to absorb.

  This settles the scope question that stood here (whether Pod needs its own reduced connection-state visual machine, mirroring some subset of Nexus's saved-but-disconnected/unassociated/incompatible-firmware states, root `CLAUDE.md` §5.6): it does. Each non-controllable state owes the user a distinct, readable answer for *why* the controls are gone — the same distinction the debug screen (§4.9) proved is real, hardware-confirmed across all five look-alike states on 2026-09-19. **Which icon represents which state was settled 2026-09-20** — see §4.6's table; the spinner needs no asset, being `lv_spinner`'s runtime-drawn arc.

- **Two colour palettes that never co-occur — decided 2026-09-20.** Themed colours apply to the operational panel; the fault screens use a fixed severity palette and **opt out of theming entirely**, so that fixed colours stay legible if a future theme payload (root `CLAUDE.md` §5.3) ever sets a background hue. That separation is what lets red serve as both the user's accent and a hard-fault colour without the two ever meaning each other.

  | | Circle | Icon |
  |---|---|---|
  | Unmuted | transparent | light grey |
  | Muted | dark grey (~`#2A2A2A`–`#333`) | accent |
  | Arc slider | — | accent |

  Red-on-`mic_off` reads as muted only *because* the glyph carries the slash — a red plain `mic` means **live/recording** in every audio UI, the opposite meaning, so the accent must never be applied to the unmuted glyph. The circle is deliberately dark rather than mid grey: red on mid grey loses contrast, and a mid-grey disc is a large lit area on an AMOLED.

  Fixed status palette, unaffected by theme: `Unanswered` and no-pairing **light grey** (transient or waiting, nothing is wrong), no-endpoint **amber** (something expected is gone and the user can likely restore it), no-Service and bad-firmware **red**. Fault icons are never rendered in the accent, since a third meaning for one colour would make "I muted my mic" and "the Service is gone" look alike.

  Colours are semantic tokens — `AURIS_COLOR_*` for themed, `AURIS_STATUS_*` for fixed — not literals sprinkled across widgets. That costs nothing now and is the difference between a themeable Pod and a red one.

- **The view mapping — built 2026-09-20** (`main_screen.c`, `decide_view`). Priority order is not arbitrary: a link fault makes every other distinction moot, because nothing downstream of it has been heard from; only then does it matter whether the Pod was told anything, and only then what it was told.

  | State | Icon | Colour | Caption |
  |---|---|---|---|
  | bus suspended (§2.7), `WAITING_HANDSHAKE` / `SERVICE_UNAVAILABLE` | `extension_off` | red | No service |
  | `REJECTED` | `release_alert` | red | Update firmware |
  | sync `UNANSWERED` | `lv_spinner`, no asset | neutral | Not responding |
  | not told yet, or not paired | `link_off` | neutral | Not paired |
  | paired, endpoint absent | `media_output_off` | amber | Card unavailable (it: Scheda non disponibile) |
  | controllable | arc, mute toggle, `LINK_OK`, the Pod name label | themed | — |

  **`WAITING_HANDSHAKE` and `SERVICE_UNAVAILABLE` deliberately share one view.** They are genuinely different inside the firmware — never introduced versus introduced and then gone quiet — and §4.9's screen exists to tell them apart. To the person holding the Pod they are one situation with one remedy: go and look at the PC.

  **It boots into the fault view, not the controls.** A Pod on a phone charger must not show a working-looking slider. `UNANSWERED` is checked before the flags for §2.8's reason — that state looks perfectly healthy from every other angle.

  §2.8's resync tap is implemented: while `Not responding`, a touch anywhere fires one `ResyncRequest` and never a bracket, since there is nothing to edit from. The target is the whole screen rather than the 116 px spinner.

  Captions are English placeholders compiled into the image, which §9.3 accepts — a new language is a firmware release either way — but `pod_settings`' `language_id` has nothing to select between yet.

- **The endpoint's identity finally reaches the screen — built 2026-09-20.** `AudioName` (`src/Auris.Service/CLAUDE.md` §16.4) had been parsed for its size and dropped since the display existed, with a comment saying there was no UI for it; the UI arrived a day later and the comment did not. The consequence was not cosmetic: **the mute glyph was hardcoded to the microphone pair**, so a Pod paired to a render endpoint drew a microphone and there was no way for Service to correct it.

  It is carried in the state mirror (`ipc/events.h`) rather than in a mailbox of its own — it is protocol truth that changes only when Service speaks, which is what that mailbox is for, and the diagnostics' reason for being separate (counters that move constantly) does not apply. Deliberately **not** guarded by `confirm_seq`: that number means "a new confirmation of volume and mute", and a rename says nothing about either, so bumping it would let a rename overwrite the provisional value a user is still holding (§2.8). Consumers compare the fields.

  **Reset on every session boundary**, alongside `flags`/`flags_known` and for the identical reason (§2.7): the endpoint the previous Service named is not this session's endpoint. Service re-sends on `Paired` rising, which covers exactly this.

  **An unknown identity falls back to the microphone rather than withholding the controls**, which is the one place this departs from §4.5's own "no controllable state, no controls" instinct. The window is unreachable in normal operation — Service sends identity *before* the `StateSync` that sets `Paired`, precisely so the controls are right when they appear — so the question is only what happens when that ordering fails. Gating the controls on `audio_identity_known` would turn a lost `AudioName` (`TrySend`, so it can fail) into a Pod permanently showing "Not paired" with no recovery; the fallback turns it into a wrong glyph until the next trigger. Same trade §9.5 makes for the calibration push: degrade to a default, never to an unusable device.

- **The link indicator moved to the rim, and the alias took its place — 2026-09-20.** Both live in the arc's 90° dead gap, stacked. The alias gets the readable width (264 px, bounded by the panel chord at the label's *bottom* edge and by the painted track at its *top* — §4.5's chord-width warning applied to a real label for the first time) and ellipsizes rather than wrapping, since a second line would run into the indicator. `LINK_OK` goes to 18 px off the physical edge — judged on the panel, not derived: 10 px cleared the rim geometrically and still sat too close to it to read as deliberate. Every pixel there is real, because its glyph is 26×14 with a line height of 14, so the label box *is* the ink and nothing absorbs an overshoot. Consistent with §4.5's existing reasoning that something glanced at rather than read should be subordinate.

  Both sit inside the dead gap on purpose, where a press is refused outright rather than snapped to an arc end — the hazard `arc_jump_to_point` already names, now with two widgets in it.

- **The label shows the Pod's own name, not the endpoint's — 2026-09-25.** It shows `PodName` (`src/Auris.Service/CLAUDE.md` §16.7), or **"Auris Pod"** when Service sends an empty name or has not sent one yet. The endpoint's alias is still received and kept in the mirror, but it is no longer drawn here; it belongs to the future settings panel. The glyph still follows the endpoint's flow.

  **Two lines when needed, measured rather than counted.** At 264 px, Montserrat 24 fits about 17 characters, or 16 if most are wide, against the 24 bytes the wire allows. The user chose to keep the limit and wrap instead of shortening it. `src/ui/text_wrap.c` measures with the real font (`lv_txt_get_width`) and picks the first tier that fits:
  1. one line;
  2. a break at a separator (a space, which is dropped, or one of `- _ . / ,`, which stays on the first line);
  3. a syllable break with a hyphen;
  4. any break with a hyphen;
  5. ellipsis on the second line, reached only if 24 of the widest glyphs cannot fit in two lines.

  Within a tier, it picks the break whose two lines are closest in width, and it never breaks inside a UTF-8 character.

  **The syllable rule is language-neutral, and that was a decision.** Real hyphenation needs a dictionary per language, and a name can be in any language. So the rule is: break before a single consonant between vowels (`mi-cro` style), before an inseparable cluster that follows a vowel (`bl br … tr`, anything plus `h`), or between two separable consonants (`uf-fi`). At least two letters must stay on each side, and a digit run is never split. Non-ASCII characters count as vowels, which is right for the accented letters that actually occur in Latin-script names. The results were checked on the host against Montserrat 24's real advance widths (for example `Scrivaniami-|crofonotest`, `Microfono|della scrivania`) before flashing. Nothing checks them on the device.

  **Wrapping grows upward.** A single line sits where the label always has (`NAME_Y`). With two lines, the second keeps that position and the first moves one line height up, to roughly y 130–157. There the track's inner edge is at |x| ≈ 155 and the mute disc (radius ≤ 120) is below it, so the same 264 px width is safe. A third line would reach the disc, which is why the wrap stops at two.

- **`LINK_OK` is confirmation, not information — decided 2026-09-20.** The green bottom indicator means paired *and* endpoint up *and* Service on, so it is visible exactly when the controls are, and any degradation is a fault state that replaces the whole screen. It therefore has no amber or red variant, ever: `auris_icons_32` is one glyph in one colour permanently. Its 32 px (≈2.5 mm) is deliberately subordinate — something always on screen should not compete with the control above it — and is glanced at rather than read.

### 4.6 Icons and assets

**Decided 2026-09-20: icon fonts, not images.** This reverses what this section previously leaned toward (image assets plus a procedurally-drawn animated slash), and both halves changed for reasons worth keeping.

RGB565 throughout for the panel (matches its packing, no conversion pass) — but the icons themselves are not RGB565 at all. **A glyph in an LVGL font is an alpha map**, 4 bpp here, with no colour of its own: the colour comes from `lv_obj_set_style_text_color()` at draw time, and the alpha does the antialiasing. That is the deciding property. Every icon on this device changes colour with state (§4.5's per-state palette below), and recolouring an alpha map is a style property, while recolouring a true-colour image with alpha is a blend that fringes at the edges. The earlier "image assets cover it simply" reasoning was about authoring effort and overlooked that dynamic recolour is the actual requirement.

The second argument is consistency. Nine icons drawn from **one font family** are guaranteed to share stroke weight and optical size; nine separately exported images have to be kept in sync by hand.

**The set is Material Symbols Rounded (Apache-2.0)**, instanced from the upstream variable font at `FILL=0 wght=400 GRAD=-25`. `GRAD=-25` is not arbitrary: the grade axis exists to compensate the stroke bloom of light-on-dark rendering, which is pronounced on a true-black AMOLED. It is a **starting point to tune on the panel**, along with weight — which is precisely why the generator below exists rather than a one-off manual export.

**Codepoints are Auris-owned, not the icon set's.** Every glyph is remapped on extraction (`lv_font_conv --range 0xE050=>0xE900`) into a private block of ours: `0xE90x` control, `0xE91x` fault, `0xE92x` ambient status. Firmware references `AURIS_ICON_*`, never a Material value, so swapping icon sets later changes one manifest and no UI code. The 0xE900 block also avoids FontAwesome's 0xF000+ region, so nothing collides if LVGL's built-in `LV_SYMBOL_*` is ever mixed in.

Two fonts, because the two render sizes are disjoint glyph sets — a status that hides the controls is always large, one that coexists with them is always small, so no glyph is ever baked twice:

| Font | Size | Glyphs | Cost |
|---|---|---|---|
| `auris_icons_128` | 128 px, opsz 48, 4 bpp | `SPEAKER` (`volume_up`), `SPEAKER_OFF` (`volume_off`), `MIC` (`mic`), `MIC_OFF` (`mic_off`), `NO_PAIRING` (`link_off`), `NO_ENDPOINT` (`media_output_off`), `NO_SERVICE` (`extension_off`), `BAD_FIRMWARE` (`release_alert`) | ~43 KB flash |
| `auris_icons_32` | 32 px, opsz 24, 4 bpp | `LINK_OK` (`link`) | ~0.2 KB |

128 px ≈ 10 mm at this panel's 326 ppi, which is the minimum comfortable finger target — the size is set by the touch target, not by taste. **A font glyph cannot be scaled at runtime in v8**, so both sizes are baked and any change means regenerating.

**Tooling**: `tools/icon-gen/` — `icons.json` is the manifest (glyph names, our codepoints, axis values), `gen_icons.py` emits `src/ui/auris_icons.h` and the exact `fonttools` + `lv_font_conv` command lines. Generated output is committed and the generator run by hand, the same convention `tools/protocol-gen/` already follows (root `CLAUDE.md` §5.4). The UTF-8 escapes in the header are **computed, never typed** — the same reasoning `src/ui/font6x7.c` already applies to its glyph table, since a mistyped escape is invisible until it reaches a panel. Requires Node (`lv_font_conv` is npm-only) and `fonttools`; both installed on `D:\` per root `CLAUDE.md` §7.

**The generated `.c` files are not in `CMakeLists.txt` yet** — they `#include "lvgl.h"`, and LVGL is not in the build (§4.4 commits to it; §4.9's debug screen deliberately does not use it). They are committed assets waiting for that integration, not dead code.

**The mute transition is a container animation, not a drawn slash** (decided 2026-09-20, replacing this section's earlier leaning). The glyph swaps instantly to the real `_off` form; the *circle containing it* fades from transparent to a dark-grey fill and shrinks ~8–10% of its diameter before rebounding with `lv_anim_path_overshoot` (~120 ms in, ~200 ms out). Three reasons it won: it lets the genuine Material `_off` glyphs do the work instead of faking their knockout gap with a background-coloured underline; shrink-and-rebound is a press affordance that maps onto the finger that caused it, where a self-drawing slash is decoration; and a persistent fill keeps the state legible *after* the animation, which a transition effect cannot. It also keeps the animated region a small central disc, which is what §4.3's tearing constraint asks for.

One constraint that falls out and is not adjustable later: **the icon cannot shrink with the circle**, since the glyph is a fixed bitmap. The circle breathes around a stationary icon — arguably better, but it is a property of the technique, not a choice.

### 4.6.1 Panel icons and text fonts (added 2026-09-25)

- **`auris_icons_48`** (48 px, opsz 48, 4 bpp) holds two groups:
  - the settings panel's buttons: `DISPLAY` (`brightness_medium`), `ROTATE` (`rotate_right`), `LANGUAGE` (`language`), `INFO` (`info`), at `0xE930`–`0xE933`;
  - `SMALL_*` versions of the fault glyphs plus `SMALL_UNANSWERED` (`sync_problem`), at `0xE938`–`0xE93C`, for the panel's bottom status.

  The fault glyphs are baked a second time on purpose, which departs from "no glyph is ever baked twice" above. A glyph cannot be scaled at runtime, and the panel shows a fault at a size that coexists with other content.
- **Text fonts.** `auris_text_24` and `auris_text_18` are Montserrat Medium with ASCII, Latin-1 Supplement and `…`, generated by the same tool (`icons.json` → `text_fonts`). They replace the built-in `lv_font_montserrat_24`, now disabled in `lv_conf.h`. This closes §4.8's Latin-1 item: Italian and non-ASCII device names now render.

### 4.7 Two LVGL v8 gotchas worth keeping for whoever writes the real widget code

- `lv_anim`'s `ready_cb`/`start_cb` do **not** fire per-repetition with `LV_ANIM_REPEAT_INFINITE` + playback (confirmed by reading `lv_anim.c` directly) — any per-leg logic (counter, haptic tick) must hook `exec_cb` instead, which does run on every value change unconditionally.
- `gpio_set_irq_enabled_with_callback()` installs **one shared callback for all GPIO IRQs on the chip**, not one per pin — calling it again for a second IRQ source silently replaces the first registration. Any future second GPIO-IRQ source (a real TE line, another sensor) alongside touch (§5) must dispatch through one shared handler that checks the `gpio` parameter, not a second call to this function.

### 4.8 Open items

- Buffer band height — **28 lines as of 2026-09-20** (§4.10), chosen against the SRAM budget rather than the vendor's 1/8 precedent. Still the tuning knob to measure once real animation load exists; nothing has been profiled.
- ~~v8 vs v9~~ — **decided 2026-09-20** (§4.4): v8.4.0, vendored, with the port kept cheap by confining display- and input-facing `lv_*` calls to `src/ui/lv_port.c`.
- ~~Pending/optimistic-state visualization~~ — decided 2026-09-19, see §4.5 and §2.8; **implemented 2026-09-20**, and §5.4's third defect is what it cost to get right.
- ~~Whether Pod needs a reduced connection-state visual machine at all.~~ — decided 2026-09-19, built 2026-09-20 (§4.5's view table).
- `LV_MEM_SIZE` is still the vendor's 48 KB, tuned for the vendor's demo UI rather than this widget tree (§6.4). Nothing has measured it.
- ~~Icon technique~~ — decided 2026-09-20 (§4.6): icon fonts, Material Symbols Rounded, Auris-owned codepoints, container animation rather than a drawn slash.
- Font weight and grade (`wght=400`, `GRAD=-25`, §4.6) — starting values, to be judged on the panel and regenerated. The only open item here that needs *hardware* rather than a decision.
- ~~Text font for the fault labels and the name label~~ — **closed 2026-09-25** by `auris_text_24`/`_18` (§4.6.1). Original note: LVGL's built-in Montserrat covers ASCII; a localised string table needs it regenerated with Latin-1 Supplement (§9's `language_id`). This became less hypothetical with the alias: that string is a *Windows device name*, not one of ours, so a non-ASCII endpoint name is an ordinary case rather than a localisation feature. Montserrat 24 renders what it lacks as nothing.
- ~~**Whether 24 characters actually fit the alias label.**~~ — **answered 2026-09-25** by the user on the panel: about 17 fit, 16 if most are wide. The label now shows the Pod's name and wraps to two lines rather than shortening the limit (§4.5). Two things are still open: judging the wrapped layout on the panel, and the settings panel's own answer for the endpoint alias, which will reuse `text_wrap`.
- **`volume_off`'s optical centring** (§4.6's `nudge_x`). `mic_off` needed +2 px because its box has to contain the slash and the two glyphs alternate in place; `volume_off` has the same construction and has never been on a panel. No value is invented for it — the manifest's own note says it is judged by eye against the glyph it alternates with.

### 4.9 The on-Pod debug screen — the display's first real consumer

> **Out of the build since 2026-09-20, and not deleted.** `src/ui/debug_screen.c`, `text_panel.c` and `font6x7.c` remain in the tree but are absent from `CMakeLists.txt`. Their ~37 KB of band buffers are what forced the choice — LVGL's own draw buffers replace them, and holding both would have been the single largest avoidable claim on SRAM.
>
> **The dev-tools panel replaces it, ported onto LVGL** (user's decision, 2026-09-20): reachable from a button inside the settings panel, dismissed by a side swipe, and costing nothing while hidden. That reverses this section's "no LVGL, deliberately" on a change of premise rather than of taste. The argument held while the screen came up unconditionally at boot; it stops applying the moment access is gated behind an LVGL settings panel, because a broken LVGL makes the screen unreachable no matter what renders it. The second half of the rationale expired too: the five look-alike states below are now each given a distinct icon by the *production* UI (§4.5), so what is left for the dev panel is counters — which are only meaningful when the firmware is otherwise working. Not built yet; §5.4's touch counters (`ft6146_stats_t`) are waiting for it.
>
> **What is kept, at zero runtime cost, is the LVGL-free path itself** — the one case where independence still pays is diagnosing the display layer during a future bring-up, and that is a case one builds a special firmware for anyway. The columns will need a monospace font in LVGL; `lv_font_unscii_16` is enabled for it.

Built and hardware-confirmed 2026-09-19. It exists because **five distinct firmware states all present identically from the host — the Pod simply stops emitting**: `ServiceStopping`, `HandshakeRejected`, orphaned, audio-unavailable, and service-died-silently. Phases 5 and 6 of the duplex campaign (`docs/clipboard/pod-duplex-test-plan.md`) cannot tell them apart without it, which is what made it a prerequisite rather than a convenience. All five now read differently on the panel, confirmed on hardware:

| State | Reading |
|---|---|
| `ServiceStopping` | `LNK WAIT` |
| `HandshakeRejected` | `LNK REJECT` |
| orphaned | `LNK ACTIVE` + `FLG P0 A0 C0` |
| audio endpoint absent | `LNK ACTIVE` + `FLG P1 A0 C0` |
| host died silently | `LNK NO SVC` — **but only once the Pod next emits**, see below |

**The last row is conditional, and became more so when the interaction simulator was removed (§3.2).** The stall clock runs against a frame *in flight*; a host killed without `ServiceStopping` leaves nothing queued, so there is nothing to time out. During the campaign the simulator produced a gesture every 3 s, so a silent kill was always caught within one cycle — which is how `NO SVC` and the 135 drops were observed at all. With Core 1 cleared, the Pod emits nothing unprompted, so **it stays `LNK ACTIVE` indefinitely**, mirroring a session that has ended, until intent is produced: a touch, once touch exists, or a host injection. §16.5's lazy detection taken to its limit — correct, and exactly the accepted trade, but worth knowing before reading a panel and concluding the link is healthy.

Note also what this costs the screen while touch is missing: an idle `ServiceStopping` and an idle silent kill both show `PND 0 STL 0`, differing only in `LNK WAIT` vs `LNK ACTIVE` — so the pairing that separated them during Phase 6 is temporarily doing less work. It resolves itself when touch lands, because a real user is the traffic source.

In production the window is narrower than it looks: a forced kill without `ServiceStopping` is mostly an OS-shutdown event, and a bus-powered Pod loses power at that point anyway. The stale-`ACTIVE` state is therefore a real but occasional condition, not a routine one.

Plus two the campaign added: `SYN UNANSWERED` (§2.8 — link healthy, Service not answering, the case that looks *healthy* from the host while every gesture is reverted) and `FLG NOT TOLD` (told nothing yet, which is **not** the same as told-you-are-orphaned — both carry `flags == 0`, so `flags_known` is carried across to Core 1 specifically to keep them apart).

**It is a screen, not a USB debug channel — and not the Bulk pair.** A debug channel over USB goes dark in the one case that most needs watching, the host being gone; the Bulk pair would additionally break §2.3's channel exclusivity and introduce the very contention it was meant to measure.

**No LVGL, deliberately, even though §4.4 commits to it for the real UI.** This surface is ten lines of fixed-pitch text with no widgets, and its job is to be readable when other things are broken — a diagnostic running on the largest subsystem in the build reports "healthy" exactly when the build is healthy. Nothing is thrown away by deferring: LVGL will sit on the same `src/display/` driver layer when the real widgets arrive.

Structure, bottom to top:
- `src/display/qspi_pio.{pio,c,h}` — the PIO/DMA bus. The two-instruction PIO program is the vendor's verbatim (it *is* the hardware interface); the C around it is ours. Three deliberate departures from the vendor BSP: the 1-bit command path pushes to the FIFO directly instead of through a caller-sized variable-length array on the stack; the black fill uses a parked DMA read pointer, so a full-screen clear costs zero bytes of SRAM rather than a buffer the size of the region; and the wait drains the PIO before CS is released, where the vendor drops CS from the DMA-done IRQ while the FIFO still holds bytes.
- `src/display/co5300.{c,h}` — panel init, write window, async flush + explicit wait. `co5300_init` takes a **heartbeat callback** rather than calling the watchdog itself: it blocks ~440 ms, and §3.4's rule (a core asleep in a long routine is indistinguishable from a wedged one) is better expressed in the signature than in a comment someone has to remember.
- `src/ui/font6x7.c` — 512-byte uppercase ASCII table, glyphs written as binary literals so each character's shape is readable in the source. A typo in a font table is otherwise invisible until it reaches a panel.
- `src/ui/text_panel.c` — 10 rows × 16 chars, 6×7 glyphs at ×3, a 384×240 grid centred on the panel. The grid's width is bounded by the **chord at its outermost row** (~398 px), not the 466 px diameter (§4.5). Per-row dirty tracking means a steady screen costs one comparison per row and no bus traffic; changed rows are pipelined across two band buffers, so row N+1 rasterizes while row N is still being DMA'd. Each row is its own 384×24 write window, comfortably inside one partial-flush band — so this surface satisfies §4.3's "keep the changing region small" constraint by construction.
**Row 9 changed after Phase 5** (`R<live>/<live> P<peak>/<peak> D<drops>`, capacity no longer given a column — it is a compile-time 16). The live pair read `0/0` for entire saturated runs and was *not* wrong: the screen samples on its tick, and a ring that fills and drains between two ticks is invisible to it. Instantaneous occupancy answers "is it backing up right now"; only a high-water mark answers §3.5, so the peaks are tracked inside `event_ring_push` rather than sampled here. `D` counts pushes refused for want of a slot and **saturates** — a counter whose job is "this left zero" must never return to a small value, or a catastrophic ring reads as clean and the row's red highlight switches back off.

**Row 6 changed too**: `DRP <this session>/<since boot>`, the session count zeroed where the TX queue is already flushed on a `HandshakeRequest` (§2.4). Two numbers rather than a choice between them, because each destroys what the other preserves. A since-boot figure alone cannot say whether the *current* session is healthy — during Phase 5 a fresh session opened displaying `DRP 135`, inherited from the host that had just died. But resetting on `Handshake` and keeping only that would have been worse: drops accumulate while a host is dying and are read only after reconnecting, so the reset would have zeroed them at the exact moment someone looked, and the frame-budget finding would never have surfaced. Red keys on the session count; an inherited total shows amber, because it is history rather than an alarm.

Related, from the same pass: `UP` now comes off the 64-bit µs clock. `to_ms_since_boot()` is `uint32_t` and wraps at ~49.7 days, which on the one row whose job is reboot detection would read as a reboot that never happened. Counters that feed *decisions* needed no change — `STL` and `tx_pending` are `uint32_t` differences, where the wrap cancels, and `confirm_seq` is only ever compared with `!=`.

- `src/ipc/diag_mailbox.c` — Core 0 → Core 1 counters (TX drops, pending, stall clock, ring occupancy, last inbound ID, bracket and resync phase), as a second single-slot seqlock. Separate from the state mirror rather than bolted onto it: the mirror is protocol truth that changes when Service speaks, these are counters that move constantly, and merging them would republish the mirror on every counter tick.

**Pixel byte order, settled 2026-09-19**: the panel takes RGB565 **MSB-first**, so a little-endian `uint16_t` must be stored pre-swapped. `TEXT_RGB565` in `ui/text_panel.h` is the one place that happens. Confirmed from four colours at once — green rendered as red, amber as blue, mid-grey as near-black, white unchanged — which agrees with the vendor LVGL port's own `LV_COLOR_16_SWAP=1`. An earlier reading of the P0 bring-up suggested a plain ordering; that was a misreading of a test which only ever checked that three colours *differed*, not which was which.

Cost: ~33 KB flash, ~43 KB SRAM, of which 36.9 KB is the two band buffers.

### 4.10 LVGL integration

Built and hardware-confirmed 2026-09-20. `src/ui/lv_port.c` is the whole of it, for §4.4's stated reason.

**Draw buffers: two bands of 28 lines, 51 KB together.** Not the vendor LVGL port's 1/8 screen (58 lines, 106 KB). §4.2 already gives the reason — the bus is not the bottleneck, so buffer size should be chosen against the SRAM budget, and it asks the pair to stay inside ~60-80 KB. Even on purpose: `round_cb` snaps every area outward to the panel's even/odd 2-pixel addressing (§4.3), and an odd band height would make LVGL shrink its own chunking to compensate. It does handle that correctly — `get_max_row` in `lv_refr.c` decrements until the rounded height fits — but there is no reason to make it work.

**The flush waits at entry, not at exit.** `flush_cb` drains the previous transfer, starts this one, and reports ready immediately. That ordering is what produces the overlap §4.2 wants: band N's DMA runs while LVGL rasterizes band N+1 into the other buffer. It is safe *because* there are two buffers — LVGL draws into the other one next, and this one's transfer has been waited on by the time it comes back. **With a single buffer this would be a use-after-free of the pixels being transmitted**, so a drop to one buffer must move the wait to the exit. `lv_port_tick` waits once more after `lv_timer_handler` returns, which releases chip select before the core sleeps.

**`flush_cb` beats the watchdog, per band.** One `lv_timer_handler` call rasterizes and flushes every invalidated band, and a full-screen repaint is 17 of them, so this core can be inside that one call far longer than a loop iteration — exactly §3.4's trap, arriving through the UI that replaced the 4.9 s simulated drag. Beating per band bounds the blind window to a band rather than a frame.

**`lv_conf.h` deviations from the v8.4.0 template**, each carrying an `AURIS:` comment in the file so a future template diff can tell our decisions from upstream's defaults:

| Setting | Value | Why |
|---|---|---|
| `LV_COLOR_16_SWAP` | 1 | The CO5300 takes RGB565 MSB-first (§4.9). Getting it wrong renders green as red rather than failing. |
| `LV_TICK_CUSTOM` | 1, `to_ms_since_boot` | Removes a 1 ms timer whose only job would be `lv_tick_inc`. The 32-bit wrap at ~49.7 days is harmless because LVGL only takes unsigned differences of it. |
| `LV_DPI_DEF` | 326 | Measured, not defaulted: 466 px across 1.43". LVGL sizes default paddings through `LV_DPX`, which at the stock 130 come out physically tiny on a screen this dense. |
| `LV_INDEV_DEF_READ_PERIOD` | 5 | §5.4's first finding. Only the timer's starting value — `lv_port.c` then sets it from the tunable. |
| `LV_FONT_UNSCII_16` | 1 | Monospace, for the dev-tools panel's columns. |
| `LV_FONT_MONTSERRAT_24` | 1 | The caption under a fault icon. 14 would be ~1.1 mm tall here. |
| `LV_FONT_CUSTOM_DECLARE` | the two icon fonts | §4.6. |

**Cost:** 51 KB of draw buffers plus LVGL's 48 KB heap (`LV_MEM_SIZE`, the vendor's figure, still to be re-measured against the real widget tree per §6.4) — 106 KB of SRAM against 520 KB total, which is also 37 KB *less* than before, because `text_panel`'s band buffers left the build with it. Flash went from 29 KB to 326 KB, 7% of the 4 MB image budget; roughly 43 KB of that is the icon fonts (§4.6).

### 4.11 The settings panel (built 2026-09-25, tried on hardware by 2026-09-28)

`src/ui/settings_panel.c`. It is specified by the user, and every point below is theirs unless marked otherwise.

**Shape and motion**
- **It is a disc, not a rectangle.** The panel and each page are full-size circles in `AURIS_COLOR_PANEL` (just off black, so the round edge is visible while it slides). They live on LVGL's top layer.
- **It follows the finger in real time**, with no stepping.
- **Tearing is accepted.** This is a full-screen sweep of the kind §4.3 warns about. The user's call is that it cannot be fixed and is not worth designing around.
- **Solid disc, over black — changed on hardware 2026-09-25.** The first version faded in over the live main screen, and ran at 70–200 ms per frame (measured with the `POD_PERF_MONITOR` readout). The dominant cost was the screen underneath: LVGL never skips drawing the screen under a top-layer object, however opaque, so the full-circle arc was rasterised in every band of every frame. Several variants were measured on the panel (fade on or off, round or square edge, main screen drawn or not). The user chose no fade, round disc, and main screen not drawn while the panel is anywhere on screen (`main_screen_set_covered`, via opacity, since `show_view` owns the hidden flags).
- **Pages appear instantly** (user); only the swipe that closes one animates.
- **Touch is sampled during rendering too** (`lv_port.c`, touch queue). This covers every touch interaction, since `touch_read_cb` is the only input path. It only changes anything while a frame is being flushed: on an idle screen the queue is empty and the read is direct, exactly as before. LVGL otherwise reads input only between frames, which at slide frame times left a swipe with one or two samples. Samples are queued with their capture time, and the slide's speed is computed from those times (`lv_port_input_time`). The FT6146 driver now also records the lift point on every release; before, it kept the last read position, so a flick read as a finger that had stopped.
- `LV_MEM_SIZE` is 72 KB provisionally. It was raised on a wrong premise: plain `opa` needs no layer in 8.4. Measured use with the panel built is 14% (about 10 KB); with the Info page open, the heaviest page, 29% (about 21 KB) and 2% fragmentation (2026-09-28, §6.6). It could come down by roughly 40 KB while keeping twice the peak; left at 72 KB while RAM is not short.

**Release rule** (`slide_release`), shared by the panel and the pages:
- A flick faster than `slide_fling_px_s` decides by its direction alone.
- Otherwise, any clear movement decides by its direction: reversing before release means "put it back". "Clear" means faster than an eighth of the fling speed.
- A finger held still decides by position against `slide_commit_pct`.

The panel then travels the rest of the way at `slide_settle_px_s`, a constant speed rather than a constant duration. All three values are calibration in `input_tunables.h`, as starting values nobody has judged on hardware.

**Opening.** A downward-dominant drag opens the panel. It can start from the mute area, or from anywhere in a fault view, because the panel works whatever the pairing state. The arc's annulus is excluded, because a drag there adjusts the volume. The choice is made once, when the press crosses `move_cancel_px`. The panel starts under the finger, with no jump by that threshold.

**Inside the open panel**
- The buttons are 104 px round icon-only buttons, in as few rows as three to a row allows, spread as evenly as they go: 4 is 2 + 2, 5 is 2 + 3, 7 is 1 + 3 + 3. The shorter row, if any, is the top one, centred, since the circle is narrowest there (user, 2026-09-28).
- **The rows and the bottom status scroll together, and nothing but the round glass clips them** — there is no rectangular window. Everything is anchored at the bottom (`panel_layout`): with the scroll at its bottom end the status sits exactly where the main screen's name does, a second line pushing the first up as there. A layout that fits never moves, and is centred on its full rows (all but a shorter top one), so the widest part of the layout lies across the widest part of the circle — 2 + 3 puts the three on the centre line, 2 + 2 straddles it (user, 2026-09-28) — but never closer than 24 px to the status. A layout that scrolls rests stacked up from the status with that gap.
- **It scrolls only when the top row, at rest, would sit further from centre than that row's reach** — how far a row of that width may go with every button whole inside the circle less a 30 px margin — the rim gap of a bottom triplet above a one-line status, so the list ends as far from the edge at its top as at its bottom (`row_reach`: ~80 px for three, ~136 for two, ~151 for one). Scrolling to the other end brings the top row to exactly that reach. With today's four or five buttons nothing scrolls. When the status changes while the panel is open (alias rewrapped, fault shown or cleared), the layout is recomputed and the scroll clamped; at the bottom end it stays there.
- **A curved scrollbar** runs along the right-hand rim of every scrolling surface — the panel's list, tall pages, the benchmark summary (60° centred on 3 o'clock, 3 px in from the edge so it stays clear of the buttons, an `lv_arc` on the disc, display only), shown only when the content scrolls: a dim track, and a thumb whose length is the share of the list on screen and whose position follows the scroll.
- **Momentum scrolling** on every scrolling surface (the panel's list, tall pages, the benchmark summary): released faster than `scroll_fling_min_px_s`, a list carries on, slowing at a constant `scroll_decel_px_s2` until it stops or reaches an end (`kinetic_t`); a touch stops it where it is. On the panel it never carries on into closing the panel. Both values are starting guesses in `input_tunables.h`.
- **The list opens scrolled to its end.** A drag up first scrolls toward that end, and once there it moves the panel away. A drag down first brings a lifted panel back, then scrolls toward the first buttons. `apply_panel_step` does both from one gesture; LVGL scrolling is not used, because it cannot hand a drag over to something else.
- Buttons bubble their events to the panel, and a tap is recognised by distance, as on the main screen (§5.2).
- **The bottom** (the last item of the scrolling content, above) shows the endpoint's alias (wrapped by `text_wrap`, in the main screen's name position) while the view is `CONTROLS`. Otherwise it shows the current fault's small icon in its status colour. `main_screen.c` feeds it through `settings_panel_set_status`.

**The buttons**
- **Display** opens a page with three sliders: brightness, brightness when idle, and "dim after". The brightness sliders show no numbers (user); the timeout's value is in its caption. The timeout steps are 10 s, 15 s, 30 s, 1 min, 2 min, 5 min, 10 min, and never, which sits at the far right.
  - A brightness change applies live.
  - While the idle slider is held, the panel previews the idle level (`lv_port_backlight_preview`).
- **Rotate** adds 90° clockwise to the orientation on each tap (§4.12).
- **Language** opens a list of the languages in `ui/i18n.c`. Each name is shown in its own language, and a tap applies it immediately.
- **Info** shows the firmware version, protocol version, USB serial (the same string the descriptor reports) and hardware.

**Pages**
- A page appears in place. A sideways swipe in either direction closes it, with the same follow-then-release behaviour as the panel. Closing returns to the panel.
- **The panel is hidden while a page is open (user, 2026-09-28)**, the page-level version of the main screen being dropped under the panel. A page appears at once, so the panel's disappearing is never seen; a swiped page slides off over black, and the panel returns when the page is gone. The overlapping design was given up for frame rate: LVGL v8 skips nothing hidden behind another object on the top layer, so the panel and its buttons were drawn under every frame of a page's slide — the slowest case the render benchmark measured (§6.6). A full-disc snapshot, the other way out, needs 434–650 KB against ~117 KB of free RAM. The benchmark's "Page over panel" scenario still draws the overlap, so its figures stay comparable; no scenario measures a page over black.
- **A page opened with no panel under it** — the benchmark summary — covers the main screen instead, because its ring mask would otherwise show as a background-coloured band over it (`main_screen_set_covered`), and uncovers it once fully closed (user, 2026-09-28). The benchmark's own page scenarios open through a separate path and still draw what they always measured.
- Sliders don't bubble their events, so dragging one only adjusts it.
- A page is deleted when it closes and rebuilt when it opens, so it always uses the current language and costs nothing while closed.

**Persistence.** Settings apply from RAM immediately. When the panel settles hidden it calls `pod_settings_request_commit()`: a flag plus `__sev()`, serviced by Core 0's loop (§9.3's commit policy, now implemented).

**Developer tools** (Debug and Dev-Release builds only, §7.2): a **BENCH** button after the user buttons
opens the render benchmark (§6.6). It is labelled in the monospace font rather than with a glyph, since no icon
was generated for it.

**Not built yet**
- The dev-tools panel (§4.9). The Dev/normal build split it was waiting for exists now (§7.2).
- Themes.

### 4.12 Orientation, brightness and idle dimming (built 2026-09-25, tried on hardware by 2026-09-28)

- **Rotation is done in software, in `flush_cb`.** The panel has no usable hardware rotation: the vendor BSP's `set_rotation` prints "not supported", and its MADCTL is 0x00. LVGL v8's `sw_rotate` can't be used here, for two reasons read from `lv_refr.c`:
  - its 90° path flushes chunk after chunk out of one temporary buffer, which our ready-immediately async flush would overwrite while the DMA is still reading it;
  - its chunk heights are odd for most widths, which breaks §4.3's 2-pixel addressing.

  So LVGL renders the logical frame. 180° reverses the band in place. 90° and 270° transpose the whole band into one of two band-sized buffers of our own (2 × 26 KB), used alternately across flushes, and send it as **one** transfer — a rotated band is still one rectangle on the panel — which runs while LVGL draws the next band, as at 0°. The transpose works 2 × 2 pixels at a time with 32-bit accesses, relying on the rounder's even sizes and word-aligned buffers, with a per-pixel fallback otherwise. Touch gets the inverse mapping. The index arithmetic was checked on the host for all four orientations against a simulated panel, including alignment, and the block transpose against the per-pixel loop for every even band size and both quarter turns.

  **Changed 2026-09-28 (render benchmark item 3)**: the first version transposed into two 4 KB buffers in chunks, and each chunk waited on the previous transfer, so the bus hid only behind the next chunk's transpose; once the clock rose (§7.2) that cost ~4 ms of every 90° frame. Rotation now costs about 2 ms a frame (panel slide 17.1 ms at 90° against 15.2 at 0°, 220 MHz), from about 9. Detail: `docs/clipboard/pod-execution-optimization.md`, item 3.
- **Brightness is written only between frames**, at the end of `lv_port_tick` after the bus is idle, because the command shares the bus with the pixels. There are three sources, highest priority first: the slider preview, the idle level after `idle_dim_timeout_s` of LVGL inactivity, and normal brightness. A touch wakes the panel and also acts as it normally would.
- **Two scales (user's spec, 2026-09-25).**
  - **User scale:** both settings are plain 0–100%. Brightness is the level; idle is a percentage *of* brightness, and 100% means dimming changes nothing, so the feature is off.
  - **Accepted panel range:** `PANEL_BRIGHTNESS_FLOOR_PCT`/`CEILING_PCT` in `lv_port.c`, the one place that decides what user 0% and 100% mean on the panel register. The floor keeps 0% visibly lit, so no setting can black out the control that would undo it. The ceiling can sit below the peak to spare the OLED.
  - The user scale maps linearly onto that range, computed in basis points so nothing is rounded away. With a 15–90% range, brightness 70% and idle 50% give 67.5% and 41.25% of the panel.
  - **15–90% is a placeholder** until it is judged on the panel.
  - `co5300_set_brightness_raw` now takes the bare register. The vendor's 0x25-floor mapping is gone; the floor is the accepted range's job now.
  - The stored `dim_brightness` byte was reinterpreted without a layout bump. Every old value is still valid 0–100, and `pod_settings_init` re-clamps whatever it loads.

## 5. Touch-Driven Interaction

Brainstormed 2026-09-15; **built and hardware-confirmed 2026-09-20**, which turned most of this section from design into record and settled three of §8's open items. The defects that session found are §5.4. Original exploration: `docs/clipboard/pod-touch-interaction.md`.

### 5.1 Hardware facts

- Controller: FT6146, I2C address `0x38`, shared 100 kHz I2C bus.
- **Single-touch only** — `FT6146_LCD_TOUCH_MAX_POINTS = 1` in the vendor BSP, even though the generic touch-data struct has room for 5. No pinch/rotate/multi-finger gestures are physically possible; gesture design is built entirely from single-touch primitives (tap, long-press, drag, swipe-by-velocity).
- IRQ pin GPIO 20, edge-fall, pulled up. The read path is IRQ-gated, not raw-polled: `src/touch/ft6146.c` checks a flag set by the GPIO ISR and drives zero I2C traffic if it isn't set — the *bus* is never polled, so an untouched Pod costs nothing. LVGL calls the read callback on its own timer regardless, so the *function call* is periodic even though the expensive operation is not.

  **Accepted as compliant with root `CLAUDE.md` §4.1, decided 2026-09-20** (§8's open item closed). §4.1 is about not re-querying *state* on a timer, and nothing here does. The alternative — a fully IRQ-driven `lv_indev_read()` — turned out to be worse than "more plumbing for marginal benefit": it would deliver exactly one read per interrupt, which is precisely the pattern that loses a fast tap (§5.4), and it could not host the lift-up recovery that fixes it.

- **Also sampled during rendering, since 2026-09-25.** `flush_cb` reads the controller once per band (at most once per read period) into a timestamped queue, which LVGL drains in order. The reason and the consequences are in §4.11; the intent-ring side is in §3.5.
- **The ISR runs on Core 1**, because `gpio_set_irq_enabled_with_callback` registers on whichever core calls it and `ft6146_init` is reached from `core1_main_entry`. That is load-bearing rather than incidental: it puts the interrupt on the same core as `lv_indev`'s read, so nothing about touch crosses the cores. §3.2's reasoning holds — Core 0 does not want raw `(x, y)`, and moving touch there would put blocking I2C in the USB path.

- **The contact survives a busy core; the read does not.** The controller is an independent chip: it detects the touch and asserts INT whatever either core is doing, and holds the data in its own registers. What can be lost is our *read* of it — see §5.4.
- **Real SDK gotcha, confirmed while building a since-deleted display brick**: see §4.7's second bullet — `gpio_set_irq_enabled_with_callback()`'s one-shared-callback-for-the-whole-chip behavior applies here directly, since touch is the first (and currently only) consumer of a GPIO IRQ.

### 5.2 Interaction model

Built 2026-09-20 in `src/ui/main_screen.c`. Three user-set requirements drove the shape, and each needed a mechanism rather than a setting.

**The hit areas are circles, and they are complementary.** The user's rule: almost the whole area inside the arc toggles mute, with a safety gap from the slider, even though the visible icon is far smaller. That makes the button's *square* overlap the slider at all four corners, which must not belong to it. Both objects therefore use `LV_OBJ_FLAG_ADV_HITTEST` with an `LV_EVENT_HIT_TEST` handler, against one shared radius and the same centre — the mute area takes `d² <= r²`, the arc takes `d² > r²`. One `<=` and one `>` against one constant means no radius is claimed twice and none is left unclaimed.

| Radius from centre | Owner |
|---|---|
| 0 – 188 | mute toggle |
| 188 – 202 | slider — the user's safety gap, deliberately on the slider's side |
| 202 – 226 | slider — the painted track |
| 226 – 233 | slider — bare rim, reached via an extended click rectangle |

Rejecting a corner does not swallow the touch: `lv_indev_search_obj` returns NULL for a child whose hit test fails and its parent's loop continues to the next sibling. That only works downward, which makes **child order load-bearing** — the mute area is created after the arc so it gets first refusal.

Giving the arc the whole annulus rather than the painted track is why an off-track tap works at all. It also widened a hazard, which is the next bullet.

**A press in the arc's dead gap is refused, not snapped.** The 90° gap at the bottom is where the link indicator sits and where a thumb lands by accident. Snapping anything there to the nearer end means such a tap sets the volume to 0 or to **maximum** — the one mistake on this screen a user would actually mind. Presses within `arc_gap_tolerance_deg` of either end clamp to that end; deeper in they are refused outright.

Refusing needed a second mechanism to stay protocol-legal: LVGL's arc keeps tracking the finger after a press the application declined, so those value changes would leave as deltas with **no `ChangeStart` in front of them**, breaking §2.7's rule that no delta appears outside a bracket. An explicit `s_arc_bracket` latch gates every delta and the closing `ChangeEnd` on whether a bracket was actually opened — which closes the same hole for the not-controllable case, where a Pod becoming controllable mid-gesture would otherwise start emitting into a bracket nobody opened.

**Tap versus drag is decided by distance, not by `LV_EVENT_CLICKED`.** The requirement: a touch that starts on the (large) mute area but slides down is a gesture for the settings panel, not a mute toggle. LVGL's `CLICKED` fires whenever the release lands on the same object, which a downward slide inside a 376 px button does — so it is unusable here. `PRESSED` records the origin, `PRESSING` cancels the tap once travel exceeds `move_cancel_px`, `RELEASED` toggles only if uncancelled. That threshold is also the hook the swipe-down attaches to when it exists.

**Hold is detected and deliberately does not cancel the toggle.** LVGL's long-press threshold is 400 ms, which a deliberate press easily exceeds; treating a hold as "not a tap" would make the button fail for anyone pressing carefully. Long-press remains unassigned (§8); when it gets a function, that is where it takes the release away from the toggle.

**The mute toggle is one bracket around one value** — `ChangeStart`, `MuteDelta`, `ChangeEnd` emitted together on release, since a toggle is a discrete change rather than a drag (`src/Auris.Service/CLAUDE.md` §16.3).

**The arc jumps to the finger on press.** A demo arc was observed moving one step per press instead of following the finger, and the cause is in `lv_arc.c:526-541`: the value is slew-rate limited to `chg_rate × elapsed / 1000`, and `last_tick` is set *at the moment dragging begins*, so the first `PRESSING` is permitted a movement of about zero and the knob then creeps at 720°/s. `arc_jump_to_point` sets the value from the touch angle on `PRESSED`, so the widget's own `last_angle` is already the finger's and the limiter has no gap to close; `arc_change_rate` is additionally raised so fast drags are not smoothed into lag.

**Swipe** is assigned as of 2026-09-25: a downward drag from the mute area or from a fault view opens the settings panel, and a sideways drag closes a settings page (§4.11). **Long-press** remains unassigned (§8).

### 5.3 Delta coalescing — solved by quantisation, not by a rate

**Decided 2026-09-20**, closing §8's "exact coalescing rate" item without choosing a rate.

The problem stands as described: LVGL emits `LV_EVENT_VALUE_CHANGED` on essentially every rendered frame of a drag, and forwarding each one to Core 0 and from there into a 64-byte Interrupt frame would flood the ring and the endpoint far past what anyone can perceive.

The answer is that **the arc works in whole percent, while the wire works in basis points** (0..10000, `AURIS_VOLUME_FULL_SCALE`). A 0..10000 arc changes value on nearly every pixel of travel; a 0..100 arc changes at most 100 times across the whole sweep, and LVGL only fires the event when the value actually changes. So coalescing happens at the source, with no timer, no rate to tune, and no second place where the same decision could drift.

**The cost, stated rather than hidden:** a Service-confirmed 4567 bp displays as 45% and re-sends as 4500 on the next gesture. That only ever happens when the user is already choosing a new value, so it is a rounding of the starting point rather than a silent correction of a value nobody touched. User-confirmed as the wanted behaviour (1% steps).

This keeps §5.3's original architectural point intact — coalescing belongs on Core 1, before the event reaches the ring, so Core 0 forwards whatever arrives at whatever rate Core 1 decided.

### 5.4 What the hardware said, 2026-09-20

Four defects, none of which the build could catch and three of which survived reading the code. Recorded because each is a class of mistake rather than a typo.

**1. A fast tap was invisible, and the cause was the sampling rate, not the thresholds.** Roughly half of quick taps did nothing; slow ones always worked. `s_irq` is a single boolean and the read asks the controller for its *current* state — so a tap whose touch-down and lift-up both fall between two reads collapses into one flag, and the read that follows finds nothing touching. At the stock 30 ms period a 40-100 ms tap could land entirely inside one gap. The symptom looked like a threshold problem and was not: the arc, which has no threshold at all, was missing taps too, which is what pointed upstream of both.

Fixed by sampling: read period 30 → 5 ms, and Core 1's loop 10 → 2 ms, because **LVGL cannot read its input device more often than `lv_timer_handler` runs** — at a 5 ms loop the 5 ms period would land as "sometimes 10", the same beat frequency in a new place.

A second layer covers what the rate cannot: the FT6x06 register family puts an event flag in the top two bits of the X-high byte, and after a contact ends the registers still describe the lift-up and where it happened. A report showing no contact whose flag says *lift-up*, for a contact never reported, is now rebuilt as one press followed by a release. **Speculative by design** — this part may not populate those bits like its FT6206 relatives, in which case the condition never holds and nothing changes — and `ft6146_stats_t.recovered` says which, rather than leaving it a belief.

**2. The arc drew a state nobody chose.** Before any touch it showed a filled right-hand half. `lv_arc_constructor` sets `value = VALUE_UNSET` with indicator angles of 135/270 left from LVGL's default look, and `value_update()` returns early while the value is unset — so an arc that is never explicitly set draws those defaults, which under a 135° rotation is exactly that half. Nothing set it, because `apply_state` only assigned the value `if (pct != s_volume_pct)` and both began at 0. **A widget must be initialised explicitly, not by the first change that happens to differ** — the same trap the view flag had been guarded against and this had not.

**3. The slider flicked back for one frame on release.** Precisely the failure §2.8 was written to prevent, reintroduced by ignoring the field that exists to prevent it. `ipc/events.h` states the contract plainly — Core 1 "adopts volume/muted only when this number moves" — and `apply_state` was adopting `snapshot->volume` every tick, so the first tick after release overwrote the user's provisional value with the still-old confirmed one until the resync jumped it forward again. **The snapshot always carries a volume; only `confirm_seq` distinguishes "something to read" from "something new to believe."**

One detail that makes the fix correct rather than merely better: a confirmation arriving while a finger is down returns *without* consuming `confirm_seq`, so it is still owed and is taken on the first tick after release. Marking it adopted there would have discarded it silently — the opposite failure, and a quieter one.

**4. `lv_indev_t` has no `read_timer`** — it lives on `lv_indev_drv_t`. Caught by the compiler, noted only because the period is now set from a tunable rather than from `LV_INDEV_DEF_READ_PERIOD` alone.

**5. The first tap after a long idle was lost (found 2026-09-29/30, firmware 0.5.0).** Reported 2026-09-22: after a long idle the first tap did nothing and the second worked. An ISR-level record of INT edges showed **no edge at all** for the lost tap, so the read path was not at fault: the controller never reported it. Writing G_CTRL = 0 at boot does not keep this part out of its slow "monitor" scan after a longer idle, and a quick tap there raises no interrupt. `ft6146_init` now also writes `0x89 = 0x08` (monitor scan period as fast as active) and `0x87 = 0xFF` (monitor mode entered as late as possible), once at boot, best effort like G_CTRL. No polling and no bus traffic while idle. Confirmed by a day of taps after 30+ minute idles with the same writes applied by hand; one very quick, light tap still missed and is treated as an outlier. The diagnostics that found it (a Touch page in the settings panel, the edge record) stay on the unmerged branch `debug/pod-first-tap-lost`, with the investigation in its `docs/clipboard/pod-first-tap-lost.md`.

## 6. Execution & Resource Budget

Brainstormed 2026-09-15, not yet measured on real UI/workload — this section is deliberately more "how to think about it" than "the final numbers," since those need real widgets and a profiler to be honest. Full detail: `docs/clipboard/pod-execution-optimization.md`.

### 6.1 Flash execution (XIP) placement

RP2350 executes from external QSPI flash via XIP with a cache in front of it; a cache miss during execution stalls the CPU. The vendor BSP already marks its DMA-done ISR `__no_inline_not_in_flash_func` — a real, working precedent to extend, not a new technique. Candidates: both cores' ISRs (DMA-done, GPIO/touch IRQ, doorbell IRQ), the cross-core ring-buffer push/pop, `tud_task()`'s innermost dispatch if profiling shows it matters. Don't blanket-apply — SRAM is the scarcer resource here (§6.4), so only measured hot paths move, not whole subsystems (LVGL's own draw code should stay XIP; it's too large to be a realistic SRAM candidate). **Reversed, 2026-09-28: all of LVGL's code runs from SRAM**, plus `src/ui/lv_port.c` — ~170 KB, leaving ~164 KB of RAM free — placed by an override of one pico-sdk linker include, `linker/default_text_excludes.incl`, not by editing LVGL. Fonts and other read-only data stay in flash. The panel driver (`co5300.c`, `qspi_pio.c`, 2 KB) joined it with the rotation work, measured as no gain and kept on purpose as cache relief for the code still in flash. Measured 50–69% faster per frame than running from flash across the render benchmark (§6.6); moving only the draw core first gave about half of that, and left the numbers shifting by up to 14% between builds of identical code, which moving the rest removed. Other code stays XIP. Detail: `docs/clipboard/pod-execution-optimization.md`. The premise this paragraph used to rest on — SRAM is the scarcer resource — was checked against the planned Bulk features (tunables, firmware update), which need well under 20 KB of RAM between them.

### 6.2 Compiler/linker defaults

`-O2` as the default target; `-Os` reserved for anything genuinely flash-constrained (unlikely to bind here); `-O3`/`-Ofast` only for isolated, measured hot loops. LTO (`-flto`) on from day one — real payoff given BSP + LVGL + TinyUSB + protocol + application code all linking together. `--gc-sections`/`-ffunction-sections`/`-fdata-sections` on, and worth confirming LVGL's/TinyUSB's unused widgets/classes actually get stripped rather than assumed to be.

### 6.3 PIO/DMA headroom

RP2350 has 12 PIO state machines total (3 blocks × 4); the display path uses exactly one. 11 remain unclaimed with no concrete second use identified yet — noted as headroom, not a reason to invent a use. DMA is already used for display flush with the "kick a transfer, get an IRQ, never busy-wait" pattern — worth extending to any future bandwidth-heavy need rather than adding blocking transfers under time pressure later. **SRAM-bank striping is not something this part lets anyone design around — settled 2026-09-20, replacing the "unconfirmed, not recommended either way" this paragraph used to end on.** The idea it closes is the appealing one: dedicate a bank per concurrent master, USB here, the two draw buffers there, and spare the fabric some contention. It is not expressible. The SDK's own address map is the proof — `SRAM_STRIPED_BASE` is `0x20000000` and `SRAM_STRIPED_END` is `0x20080000`, so the whole 512 KB of banks 0–7 exists *only* as the striped alias, with consecutive words landing in consecutive banks. RP2040's non-interleaved alias at `0x21000000` is not carried forward. Any allocation bigger than a word is therefore spread across all eight banks by construction, and no placement attribute changes that. The two individually addressable banks are SRAM8 and SRAM9 at `0x20080000`/`0x20081000` — 4 KB each, and the SDK already claims them as `__scratch_x`/`__scratch_y`.

Worth recording the second half too, because the premise is what misleads rather than the addressing: there is no lock to avoid. Bank arbitration is combinational logic in the bus fabric, not a semaphore — it costs nothing in software and stalls a master only when two of them hit the *same* bank in the *same* cycle. Striping is the mitigation for that, spreading any two access streams across eight banks. Dedicating a bank to the display DMA would make its contention worse, not better, by guaranteeing it collides only with itself. The default arrangement is already the better of the two.

### 6.4 Memory budget

The vendor's `LV_MEM_SIZE` (48 KB, LVGL's own internal heap, separate from display draw buffers) was tuned for the vendor's demo UI, not Auris Pod's real widget tree — a sane starting point, needs re-measuring once the mute+arc+connection-state widget tree is real. Favor static/pool allocation over ad hoc `malloc` outside LVGL's own arena wherever the object count is fixed (mostly true here) — avoids fragmentation risk on a device meant to run indefinitely. Both cores' stacks, the two ~54 KB render buffers, LVGL's heap, USB buffers, and protocol/state structs all draw from the same 520 KB total — a running budget table is worth keeping once real numbers exist rather than discovering an overrun at link time.

### 6.5 FPU vs. fixed-point

Cortex-M33 has a real hardware single-precision FPU — LVGL's `float`-based easing/arc math is not the obvious problem it would be on a plain M0/M0+, and pre-emptive fixed-point conversion isn't worth it without a profiler pointing at a specific hot loop. "Trust the FPU, measure before optimizing" fits this hardware better than generic no-FPU MCU folklore.

### 6.6 Profiling approach

**The render benchmark (built 2026-09-28)** is the measuring stick for rendering work: Settings panel → BENCH →
Start, in Debug and Dev-Release builds only (§7.2). It holds the main screen in a fixed state, ignores touch,
and forces every frame of six scripted scenarios (panel slide, the same at 90°, page slide over the main screen,
arc sweep, full redraw, page over the open panel), timing each with `time_us_32` and splitting it into drawing,
bus wait and rotation from counters in `lv_port.c`. The summary page shows per scenario the frame count, pixels
per frame, average/95th/best/worst frame time and the split, plus build, clock and whether Service was
connected. Code: `src/ui/render_bench.c`; results and their history: `docs/clipboard/pod-execution-optimization.md`,
"Measurements". **The test is frozen** — scenarios and layout change only on the user's explicit request, so
every result stays comparable. First finding: runs of one build agree within ~0.5%, but identical rendering code
moves by up to ~15% between builds, from where it lands in flash (XIP cache).

**Chip temperature (dev builds, 2026-09-28)** — `src/temp_monitor.c`. Core 0 owns the ADC: it starts it
free-running on the on-die sensor at boot and takes one sample a second (an average of 32 conversions), keeping
a 5-minute average (running sum) and peak (monotonic queue, constant work per sample on average) and the peak
since boot, published to Core 1 through a seqlock mailbox. The Info page shows now / 5-minute average / 5-minute
peak / since boot; the benchmark reads its own average of 8 conversions per frame, outside the timed part, from
the result register, which either core may read without touching the ADC's configuration. The sensor is
uncalibrated: expect a fixed per-unit offset of a few °C, so compare runs, not absolutes.

**Info page diagnostics (dev builds, 2026-09-28)** — five translated cards below the Info rows, read once a second
and **only while the page is open**: *Processor* (CPU clock measured by the frequency counter, core voltage as
the regulator's setting, uptime, last reset), *Clocks* (USB measured; flash = clk_sys over the divider the boot
ROM left in the flash controller; display bus), *Memory* (LVGL heap use and fragmentation, and Core 1's stack
peak, §3.4), *Chip temperature* (`temp_monitor`), *USB bus* (2026-10-01: the last bus event and how long ago,
and how many mounts, unmounts, suspends and resumes, §2.7). The refresh timer is deleted with the diagnostics
section itself, not with one of its cards: on 2026-10-01 adding the USB card detached it, the timer outlived the
page and wrote into freed labels, and the Pod rebooted soon after the page closed. Readings are `src/chip_info.c`. A measured clock more than 1% off its setting, and a reset by
our own watchdog, show amber. The last-reset cause is captured first thing in `main()`: `watchdog_enable`
writes the marker the SDK uses to tell our watchdog from the boot ROM's restarts (which also go through the
watchdog, after every `.uf2` copy), so read later every run looked like a watchdog reset — found on hardware.
First readings at 220 MHz: flash 73.3 MHz (the ROM's divider is 3), LVGL heap 29% with the Info page open.

Use the Cortex-M33's DWT cycle counter for actual hot-path measurement (buffer-size/band-height tuning in §4.2, any future fixed-point question in §6.5) rather than guessing from code inspection — the only way those tuning questions get answered with real numbers instead of vendor-precedent guesses. Logging without disrupting timing: UART or RTT, not `printf`-via-USB-CDC, since the real descriptor set (§2) has no CDC interface at all (unlike the throwaway debug bricks, which used `pico_stdio_usb` for exactly this reason and can't be a model for the real firmware's logging path).

## 7. Toolchain & Build Environment

Verified working end-to-end (configure *and* build, not just configure) as of 2026-09-15, across every debug brick built since. Root `CLAUDE.md` §7's `D:\` install-location constraint applies; this is the Pod-specific detail that constraint defers here.

- **pico-sdk 2.3.1** at `<ProgramFiles>\RaspberryPi\pico-sdk`; **picotool 2.3.1** at `<ProgramFiles>\RaspberryPi\picotool-2.3.1` (its CMake package hardcodes the binary path as a sibling unversioned `picotool\` folder — fixed by copying `picotool.exe` there); **ARM GNU Toolchain 15.2.1** (xPack) at `<ProgramFiles>\xpack-arm-none-eabi-gcc-15.2.1-1.1`, validated against pico-sdk 2.3.1 from a real from-scratch build.
- **Second dev machine (work PC, set up 2026-10-02), no D: software drive**: the same versions under `<ProgramFiles>` instead — `xpack-arm-none-eabi-gcc-15.2.1-1.1`, `RaspberryPi\pico-sdk` (2.3.1, cloned with submodules), `RaspberryPi\picotool-2.3.1` plus the sibling `picotool\` copy; Visual Studio 2026 Community at `<ProgramFiles>\Microsoft Visual Studio\18\Community`, the Windows 11 SDK 10.0.26100 at its default `<WindowsKits>\10`, CMake 4.4.3 and Ninja 1.13.2 from winget. User environment variables `PICO_SDK_PATH` and `picotool_DIR` point at the C: copies, overriding `CMakeLists.txt`'s D: fallback; `tools/release/build-pod-release.ps1` looks under D: first, then C:. A Release build of the real project was verified there the same day.
- The Windows SDK (for `rc.exe`, needed by pico-sdk's host-side `pioasm`/`elf2uf2` tools) lives at `<WindowsKits>\10\`, not the default `C:\...` location — already installed, no new install needed.
- **Any RP2350/pico-sdk CMake build on this machine needs a real Developer Command Prompt environment (`vcvarsall.bat`)**, not just `cl.exe` on `PATH` — `vcvarsall.bat` wires up `rc.exe`/`link.exe`/`INCLUDE`/`LIB` for the *host*-side tools pico-sdk builds for itself (`pioasm`, `elf2uf2` — these run on the PC, a separate requirement from the ARM cross-compiler). Must run as a real multi-line script, not a one-line `cmd /c "A && B && C"` — `%PATH%` inside a single command line expands once, up front, silently discarding `vcvarsall.bat`'s additions if the ARM toolchain is layered on in the same line:

  ```bat
  @echo off
  call "<ProgramFiles>\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvarsall.bat" x64
  set PATH=<ProgramFiles>\xpack-arm-none-eabi-gcc-15.2.1-1.1\bin;<ProgramFiles>\RaspberryPi\picotool-2.3.1;%PATH%
  cmake -G Ninja -S "<project dir>" -B "<project dir>\build"
  cmake --build "<project dir>\build"
  ```

- Flashing: BOOTSEL drag-and-drop (`.uf2`) throughout — no SWD probe, no UART wiring exists yet (user's call, revisit only if bring-up genuinely gets stuck without it; §3.5 already flags this blocks proper dual-core SWD debugging).
- Repo convention: throwaway hardware-bring-up "bricks" live under `tools/debug/`, one folder per topic, each a standalone CMake target with its own `README.md` stating what it proves and its pass/fail criteria while the question is open. Once a brick's finding is folded back into the owning clipboard doc (or, now, this file), the brick itself is deleted — the pattern every brick referenced throughout this file followed.
- **LVGL 8.4.0 is vendored in-repo** at `src/Auris.Pod/lib/lvgl/` (§4.4, and `lib/lvgl/README.auris.md` for provenance). Upstream's own CMake is not used; `CMakeLists.txt` builds the same file list minus the examples and demos targets, which fail on the now-empty globs. No other new toolchain requirement — the icon-font pipeline's Node and `fonttools` (`tools/icon-gen/README.md`) are developer tools, not build dependencies, since generated output is committed.
- **The real project** lives at `src/Auris.Pod/` (not a brick — this one stays). Its USB layer was rebuilt against §2 on 2026-09-18 (`src/usb_descriptors.c`, `src/auris_link.c`, `src/control_link.c`, `src/pod_version.h`); the §3 multicore code predates that and was kept. It builds, and the emitted descriptor bytes were checked in the linked binary with `arm-none-eabi-objdump` rather than trusted to the static assert — the previous defect was precisely a set of inner lengths that compensated each other so the total-size assert passed. **Confirmed on hardware 2026-09-18** (enumeration, WinUSB binding, four pipes, handshake and bracketed traffic both directions). The display layer was added 2026-09-19 (`src/display/`, `src/ui/` — §4.9) and is hardware-confirmed; touch and LVGL remain deferred. The storage layer was added and hardware-validated 2026-09-20 (`src/storage/`, `src/pod_settings.*`, `boards/`, `cmake/check_image_bounds.cmake` — §9.3 through §9.5), including persistence across a power cycle and a firmware update. Its temporary harnesses have been deleted. The interaction simulator that stood in for them was removed on 2026-09-19 when the duplex campaign closed (`src/core1/core1_main.c` is what remains: screen tick, watchdog beat, injection replay). Protocol types (`generated/auris_protocol.h`) are generated by `tools/protocol-gen/`, not hand-written (root §5.4) — see that tool's own `README.md`. A standalone WinUSB test bench to drive/observe real hardware lives at `tests/Auris.PodTestBench/`.

### 7.1 Beta Releases (added 2026-09-25)

Firmware is released on GitHub on its own, apart from the PC-side release (`src/Auris.Setup/CLAUDE.md` §1–§2):

- **Version**: `src/pod_version.h` is the one source, and it stays a plain `Major.Minor.Patch` — it is what the Pod reports in its `Handshake`, whose three bytes carry no pre-release marker (`src/Auris.Service/CLAUDE.md` §16.2). "beta.N" exists **only on GitHub**, to tell successive builds of one version apart.
- **Release**: tag `pod-v<version>-beta.<N>` (the prefix keeps it apart from the app's `v<version>` tags), pre-release, with `Auris.Pod-<version>-beta.<N>.uf2` and `SHA256SUMS.txt`. Flashed by BOOTSEL drag-and-drop, as in development.
- **Dev-Release**: `-Dev` builds the same with the developer tools compiled in (§7.2), tagged
  `pod-v<version>-dev-beta.<N>`.
- **Changelog (2026-09-29)**: `CHANGELOG.md` beside this file, one section per firmware version, naming the GitHub
  release that ships it; written for users. The release script takes the version's section as the release notes and
  refuses to build without one (`src/Auris.Setup/CLAUDE.md` §8).
- **Build**: `tools/release/build-pod-release.ps1 -Beta <N>` — a clean Release build in `artifacts/pod-release/<label>/` (the developer's `build/` is never used), with the §7 toolchain setup and its log kept beside the image. `-Publish` creates the release from pushed, clean `HEAD`; `-Replace` rebuilds an existing one in place. Refuses a tag that already exists. Outward-facing, so run only on the user's go-ahead, after the built image has been flashed and checked.

### 7.2 Build Variants (added 2026-09-28)

Three builds, mirroring the PC side's (`src/Auris.Service/CLAUDE.md` §18.3):

| Build | Optimisation | Developer tools | Clock | Where |
|---|---|---|---|---|
| **Debug** | `-O0` | in | 220 MHz | `src/Auris.Pod/build/`, the default for an unconfigured folder |
| **Dev-Release** | Release | in | 220 MHz | `src/Auris.Pod/build-devrel/` locally; `build-pod-release.ps1 -Dev` when published |
| **Release** | Release | **compiled out** | 150 MHz | `build-pod-release.ps1`, in `artifacts/pod-release/` |

- **Clock (2026-09-28)**: `POD_SYS_CLK_MHZ`, project-wide, with the PLL and voltage it implies in the board
  header (`boards/waveshare_rp2350_touch_amoled_143.h`). **Only dev builds run above the RP2350's rated
  150 MHz** (user's decision): 220 MHz at 1.15 V (200 MHz also defined); CMake refuses anything but 150 for a
  normal release, and the release script passes it explicitly. The display bus divider is always a whole
  number, rounded up, so the bus is 55 MHz at 220 (75 at 150). Measured: frames about 28% faster than at
  150 MHz, benchmark peak +1.9 °C. Stability over long use is being watched; if it ever falters, 1.20 V is the
  next regulator step. Detail: `docs/clipboard/pod-execution-optimization.md`, item 2.

- **`POD_DEV_TOOLS`** is the one switch: on by default in Debug, off otherwise; the release script always passes
  it explicitly, so a stale cache never decides it. With it off, no developer code is linked (checked with
  `nm`). Today it carries the render benchmark (§6.6); the dev-tools panel (§4.9) belongs behind it too.
- **Debug is `-O0`, not pico-sdk's `-Og`, and pico-sdk's Release default is overridden** — an unconfigured
  folder used to come out as Release silently. `-O0` pays off only with a debugger, and there is no SWD probe
  yet (§7), so **hardware tests and benchmarks run on the Dev-Release** until one exists (user, 2026-09-28).
  Debug is kept building for then; `-Og` or per-file `-O0` are the fallbacks if `-O0` proves too slow for some
  timing.
- **No debug channel over USB**, considered and declined the same day: a separate interface would make the
  device composite in Debug only (§2.1), and logging on the Bulk pair bends §2.3's exclusivity. RTT through a
  probe is the intended path when there is one (§6.6).

## 8. Cross-Cutting Open Product Decisions

Consolidated from every section above — genuinely undecided items that need the user's call, not something to pick unilaterally, per this repo's standing rule that protocol/design decisions get proposed with pros/cons rather than decided solo. Each links back to its section for the full reasoning.

- ~~**Pending/optimistic-state visualization**~~ — **decided 2026-09-19** on two pieces of hardware evidence rather than taste (a late resync silently discarding a completed gesture; an unanswered `ResyncRequest` leaving every gesture reverted while the Pod looked healthy from the host). Hold the user's value with no indicator while pending; on an unanswered request, hide the controls and show the spinner. Specified in §2.8, widget side in §4.5. Not yet implemented.
- ~~**Long-press** (§5.2)~~ — **closed 2026-10-03 (user): no use for it.** It stays unassigned, and is not an open point until a use comes up. Swipe-down opens the settings panel, and a sideways swipe closes its pages (§4.11, 2026-09-25).
- ~~**Exact delta-coalescing rate**~~ — **decided 2026-09-20** (§5.3), by removing the question rather than answering it: the arc works in whole percent, so LVGL fires a value change at most 100 times per sweep and there is no rate to tune.
- ~~**Touch's IRQ-flag-gated-but-still-timer-invoked read pattern**~~ — **decided 2026-09-20** (§5.1): accepted as compliant. The alternative turned out to be actively worse, not merely more plumbing — one read per interrupt is exactly the pattern that loses a fast tap (§5.4).
- ~~**LVGL v8 vs. v9**~~ — **decided 2026-09-20** (§4.4). v8 is end-of-life upstream, so this is deferred cost, kept cheap by the one-file rule.
- **Whether the FT6146 populates the FT6206 event flag** (§5.4) — the lost-tap recovery depends on it and is written to be harmless if not. `ft6146_stats_t.recovered` answers it on hardware; nobody has read it yet, because the dev-tools panel that would show it does not exist.
- **Whether the input calibration should become persisted, user-settable values** (§9) — currently a third tunables group that lives only in RAM. Moving it into `pod_settings` costs a `POD_SETTINGS_LAYOUT_VERSION` bump and a migration (§9.5), which is why it has not been done speculatively.
- ~~**Icon technique**~~ — **decided 2026-09-20** (§4.6): **icon fonts**, reversing this file's earlier leaning toward image assets. The deciding property is that an LVGL glyph is an alpha map with no colour of its own, so the per-state recolouring §4.5 requires is a style property rather than an edge-fringing blend. Material Symbols Rounded, nine glyphs remapped to Auris-owned codepoints, two fonts, generated by `tools/icon-gen/`. The mute transition became a container animation (fill + shrink-and-rebound) rather than the procedural slash this item used to describe. What remains is tuning, not technique: weight and grade need judging on the panel (§4.8).
- ~~**First tap after a long idle is lost**~~ — **fixed 2026-09-30, firmware 0.5.0** (§5.4, item 5): the touch controller's slow monitor scan, which G_CTRL = 0 did not prevent.
- **Suspend-current USB compliance** (§2.6) — real low-power suspend state (dim/blank the display) vs. declaring the device self-powered.
- **Whether the shape-must-match-the-device rule (§2.2) generalizes** beyond the one Windows build/machine everything here was tested on.
- ~~**Pod's own connection-state visual machine**~~ — **decided 2026-09-19** (§4.5): it needs one. Whenever nothing is controllable the audio controls are replaced, not disabled, by a per-state indicator, which opts the user out of producing intent with no counterpart instead of absorbing it downstream. **Which icon means which state, and in which colour, was settled 2026-09-20** (§4.5/§4.6), closing this item completely.
- **Ring buffer overflow policy** (§3.5) — drop-oldest, drop-newest, or assert, under load heavier than anything tested so far.
- **Whether the Pod advertises its own settings catalogue** (§9) — the alternative being Nexus compiling in a list of languages/themes, which drifts the moment a firmware release adds one without touching `protocol_version`. Stable IDs already prevent an id meaning something *else*; a catalogue would additionally mean Nexus never needs to know a Pod's firmware version at all. Follows root `CLAUDE.md` §5.2's `SettingInfo` pattern if adopted. Open question within it: control channel (fixed 64-byte frames) or Bulk, since this is the first Pod→host payload whose size depends on content.
- **Blob store shape** (§9.3) — whole-set A/B banks (what §9.2's never-deltas rule implies, needs no filesystem) versus individually replaceable items (where LittleFS starts earning its ~15 KB). Not urgent: there is no confirmed blob, and only the address space is committed.
- ~~**Whether a settings write is observable from the host**~~ — **answered 2026-09-20 on hardware (§9.4)**, and the answer split in two: an established link survives it, enumeration does not. One gap remains open below.
- ~~**Outbound bracket traffic during a write**~~ — **measured 2026-09-20 (§9.4)**: 12 injections, 12 complete brackets, zero drops. What it did surface is Core 1 starvation under *continuous* writing (203–610 ms round trips), which constrains a future blob write's UI rather than a settings commit. Heavy inbound pressure remains lightly exercised rather than hammered.
- ~~**The bench never sent `AudioName`**~~ — **fixed 2026-09-20.** It had the command but sent the frame raw, so the simulator never knew: the name reverted at the next handshake and was never sent on any of §16.4's own triggers. `ServiceSimulator` now owns the identity and sends it *before* the `StateSync` that reveals the controls, on `Paired` rising, on `AudioAvailable` rising while paired, and on a rename — the same ordering and the same triggers as `AurisPair`. Same class of gap as the stale continuity rule below: a bench that diverges from Service makes working firmware look broken.
- **`Auris.PodTestBench`'s volume-continuity invariant is stale** — it expects 800-unit steps, the delta size of the interaction simulator deleted in `cd96cc5`. Injections carry an absolute target, so every injected change now reports a false violation. Bench-side fix, not firmware.
- ~~**The settings journal on hardware**~~ — **fully validated 2026-09-20 (§9.5)**: 600 consecutive saves with zero errors, covering sector rollover, region wrap and the read-back verify; then persistence confirmed across a real power cycle *and* a firmware update, reading back the 600th save's exact values.

## 9. Runtime Tunables

Added 2026-09-19. `src/tunables.h` collects every value in the firmware that is a *choice* rather than a fact. Nothing sets them from off-device yet; they are runtime state behind accessors anyway, so that making one settable later is a message and a setter call rather than a hunt for a constant baked into a comparison.

**Three ownerships, which must not be blurred.** The third was added 2026-09-20 when the UI arrived with numbers that fit neither of the original two.

- **Service-owned** — protocol timing that only means anything paired with a value on the PC: the resync wait (§2.7), the service-stall timeout, and the short `resync_grace_ms` (§2.8). **Narrowed 2026-09-19**: the resync wait's pairing with Service's `change-timeout-ms` now applies only when the Pod's own `ChangeEnd` never reached the host, since on the normal path the wait is keyed on delivery and a short grace instead (§2.8). The pairing is still real, but it governs a rare branch rather than every gesture. These are not meaningful for a *user* to set on the device: they are calibration, and the combination that works is found by measurement rather than preference. **Corrected 2026-09-21** — this bullet used to add "Service communicates the chosen figure by its own means, and decides its own half", which overstates it twice. The Pod's defaults are its working values and normally nothing is sent at all; and where a developer does send an override from a Dev-Release build, it is an arbitrary figure for that unit, not a "half" Service computed from anything of its own (`src/Auris.Service/CLAUDE.md` §18.2).
- **Pod-owned** — properties of this piece of hardware with no counterpart on the PC at all: display brightness, dimmed brightness after inactivity, the inactivity timeout, screen orientation, active language and theme. These belong on the Pod and persist there. **They exist as of 2026-09-20** in `src/pod_settings.h` — deliberately a separate file from `tunables.h`, which is explicit about holding only the Service-owned half; merging them would blur the distinction that decides what reaches flash at all. Nothing consumes them yet (the UI is deferred, §4), which is why the record is versioned: the storage can precede its callers.

  **Ownership is not the same as which UI sets it**, and the wording above ("settable from the Pod") undersold that. A Pod-owned setting can perfectly well be *changed* from Nexus, over the pipe and the wire — ownership is about where truth lives and what survives with no PC attached, not about who has a form for it. That is the exact opposite of the calibration case below, where the Pod holds no copy precisely because truth lives on the PC.

  **Stable IDs, never ordinals**, for `language_id` and `theme_id`. A position in a list means something different the moment the list is reordered, and these are eventually set by a Nexus that may know a different firmware's catalogue. Note that root `CLAUDE.md` §5.6's exact-`protocol_version` match does **not** cover this: a firmware release can add a theme or a language without touching the protocol, so the catalogue can drift while the version check reports everything fine. The durable answer is for the Pod to **advertise its own catalogue** rather than for Nexus to compile one in — the same self-describing pattern root §5.2's `SettingInfo` already commits to, for the same reason ("a client's settings UI never hardcodes anything"). Undecided, and listed in §8.

- **Calibration** — `src/ui/input_tunables.h`, added 2026-09-20. Properties of *this panel and this hardware* rather than of a relationship or of a preference: the Core 1 loop period, the LVGL input read period, the tap-versus-drag threshold, the arc's dead-gap tolerance and slew rate, and the silent-contact confirmation wait. Nobody chooses these; they are measured once and then left alone. §5.4 is where the two that moved furthest got their values.

  **Not persisted, and that is a decision rather than an omission.** `pod_settings`' record shape *is* the on-flash layout — its size selects the journal's slot size and therefore where every record lives (§9.5) — so growing it costs a `POD_SETTINGS_LAYOUT_VERSION` bump and a migration, which additionally lands in the one window §9.4 says a write must not happen in. That is a great deal to spend on values that change when a developer measures something rather than when a user prefers something. If they ever do become user-facing, moving them into that record is the right answer and these accessors are already the shape it needs (§8).

  It shares the other two groups' discipline exactly: runtime state behind accessors rather than `#define`s, and setters that clamp rather than reject. Two of the clamps carry real reasoning rather than round numbers — a tick of 0 would turn Core 1's loop into a busy spin, and a movement threshold near zero would cancel every tap, since a contact patch's reported centre always drifts a little, leaving a mute button that can never be pressed and no visible reason why.

**The Pod holds no copy of any Service setting.** It receives a number and uses it. In particular it does not know `change-timeout-ms` and does not compute the margin by which its resync wait must exceed it — that arithmetic belongs to the side that knows both halves. A copy of a value owned elsewhere, which nothing on the wire currently carries, is a number guaranteed to be a guess and silently wrong the moment the real one is tuned; holding one would have reintroduced, somewhere less visible, exactly the drift that pairing the settings is meant to prevent.

**"Service-owned" overstates it, corrected 2026-09-21.** The group name above — and `tunables.h`'s own comment about holding "the SERVICE-owned half" — reads as though the PC decides these and the Pod merely waits to be told. It does not: **the defaults in `tunables.c` are this device's own working configuration**, a Pod normally runs on them for its whole life, and the PC holds at most an optional per-Pod *override* that is sent only where one was deliberately saved (§9.1, `src/Auris.Service/CLAUDE.md` §18.2). The accurate description of this group is **overridable from the PC**, not owned by it. What the label got right, and what still separates this group from the Pod-owned one, is the part the paragraph above states: these are one half of a relationship, so the Pod must not hold a copy of the *other* half, and it must not persist an override it was handed. The name and the file comment are left as they are for now rather than churned; treat this paragraph as the definition where they disagree.

**Setters clamp rather than reject.** These will be fed from off-device, and an out-of-range value should degrade to something workable rather than leave the Pod unable to notice a dead host, or asking for a resync every few milliseconds. The setter returns what was actually adopted so a caller can report it.

**Deliberately not tunable, and deliberately absent from that file: the watchdog window and its nudge period** (`watchdog.c`, §3.4). Those are a safety mechanism rather than a preference — a bad value does not degrade behaviour, it stops the Pod recovering from a wedged core. Nothing off-device should be able to reach them.

### 9.1 Persistence: each ownership implies its own location

Decided 2026-09-19. The split above answers this, and answers it differently for each half.

**Service-owned calibrations are not persisted on the Pod.** Service re-sends them each session. Burning them to flash would put a copy of someone else's fact on the device — the same mistake §9 exists to avoid — and it would be actively wrong the moment the Pod is plugged into a different PC whose Service is tuned differently: it would start on the previous machine's calibration, silently. The value belongs to a relationship with one Service installation, so that installation holds it. There is also no window where the Pod needs one before Service could supply it, since it emits nothing until told it is controllable, and defaults cover the gap.

**Corrected 2026-09-21 — "Service re-sends them each session" was wrong, and it misled a reader on the Service side the same day.** The values in `tunables.c` are **this device's own defaults**, and a Pod **normally runs on them with nothing ever sent to it**. What the PC may hold is an optional **per-Pod override**, keyed by serial, saveable only from a Dev-Release build of Service, and transmitted only where such an override actually exists (`src/Auris.Service/CLAUDE.md` §18.2). Most sessions therefore carry no calibration traffic at all, and that is the steady state rather than a gap waiting to be filled.

**The PC side of this exists as of 2026-09-21** — `src/Auris.Service/CLAUDE.md` §19: the three values here are declared, validated, saved per serial and reported there, and only the delivery hop is still missing (§9.2 below, and Service §19.2). The firmware needs nothing for that; it already clamps and adopts whatever arrives.

Nothing changes in the firmware: the Pod still holds these in RAM only, still keeps no copy of Service's `change-timeout-ms`, still clamps whatever arrives (`tunables.c`), and still cannot tell an override from its own default once adopted. What changes is what "until told otherwise" meant — not "waiting for the real value", but "this *is* the real value unless someone deliberately overrode it for this unit".

**And nothing correlates the two sides.** An override is an arbitrary figure a developer chose for this unit, sent regardless of what that Service is running; no code on either side derives one from the other, checks them against each other, or refuses an inconsistent pair (`src/Auris.Service/CLAUDE.md` §18.2). `DEFAULT_RESYNC_TIMEOUT_MS`'s comment names Service's 1500 ms because that is where the number came from when it was picked by hand — which is the right way to record a hand-tuned default and **not** a runtime relationship. Choosing a working combination is manual calibration, and it belongs to whoever is holding the dev tools.

**Pod-owned settings are persisted in flash.** Brightness and idle dimming must survive a reboot with no PC present at all — a Pod on a phone charger is still a Pod. Persistence has to be local or it is not persistence.

**Built 2026-09-20 — see §9.3 for the map and the two stores.** The hazards this section anticipated all turned out to be real, and each is answered there rather than restated here:

- RP2350 has no EEPROM. Persisting means writing the same QSPI flash the firmware executes from, which requires suspending XIP — and **the other core must not be executing from flash during the write**. Getting it wrong is a hard fault, not a bad value. *(Answered: the SDK's `flash_safe_execute` owns the lockout; `flash_raw` is the only caller.)*
- Erase granularity 4 KB, program 256 bytes, so it wants a reserved region past the end of the image. A UF2 flash only erases the sectors the image covers, so such a region survives firmware updates — useful, but it means the layout must be version-tagged so an update can migrate or reject a stale one. *(Answered: `POD_SETTINGS_LAYOUT_VERSION`; a mismatched record reads as absent. The UF2-preserves-the-region assumption itself was confirmed on hardware 2026-09-20, §9.5.)*
- Endurance is ample for settings but not for a slider: write on settle, never per-change. *(Answered: commit on settings-panel close, so a whole dragged slider costs one write.)*
- A two-slot alternating write with a CRC is the minimum, so a power cut mid-write cannot leave settings unreadable. *(Answered, and generalised: the journal in §9.5 is the same guarantee across 256 slots rather than two, which additionally removes the erase from 15 saves in 16. It also makes a watchdog reboot mid-write harmless.)*

### 9.2 Transport: the whole set, over Bulk

Decided 2026-09-19. Calibrations travel as **one complete set over the Bulk data channel** (§2.3), not as messages on the control channel.

This is not a new decision so much as honouring one already made: root `CLAUDE.md` §5.3 already earmarks the Data channel for "firmware update, theme/config payloads". Routing settings through the control channel would have been the deviation. It also means the pause/resume orchestration §2.3 requires exists for this anyway — the marginal cost of reusing it is close to nothing, and it removes any size ceiling, so the calibration set can grow without ever forcing a migration from one channel to the other later. That last point is the same argument that settled the descriptor shape in §2.1: pay nothing now to avoid a forced change on every deployed Pod later.

**Whole set, never deltas** — the same choice `StateSync` already makes for audio state (and the reason Service never sends `SetVolume`/`SetMute` *as state*: those exist only as developer injection, `src/Auris.Service/CLAUDE.md` §16.1). A snapshot is idempotent, has no partial state to reason about, and makes re-sending after a reconnect trivially correct rather than a sequence to orchestrate. The flow is whole-set at both hops: Nexus sends the complete set to Service over the pipe on an explicit Save, Service sends the complete set to the Pod.

### 9.3 The flash map and the two stores

Designed and built 2026-09-20. Source of truth for the numbers is `src/storage/flash_layout.h`; this section is the reasoning behind them.

**Hardware ground truth, and a correction.** The QSPI part is a **`W25Q128JVSI`** — 128 Mbit, **16 MB** — confirmed three ways: the schematic in `WaveShare RP2350 Touch AMOLED datasheet.pdf`, the device's own silkscreen, and the vendor's published specification. 4 KB sector erase, 256-byte page program. Until this date the build declared `PICO_BOARD pico2`, whose SDK header hardcodes 4 MB; we had copied that line from WaveShare's own demo, where it is harmless because nothing there comes within two orders of magnitude of the bound. It is not harmless here. A region derived from `PICO_FLASH_SIZE_BYTES` would sit at the 4 MB mark — real, addressable flash, so nothing would look broken — and would **move** if the constant were later corrected, so every deployed Pod's settings would read as absent and fall back to defaults. A silent factory reset delivered by a firmware update, with no crash to point at it. Hence `boards/waveshare_rp2350_touch_amoled_143.h`, and hence absolute addresses below rather than arithmetic on an SDK constant.

**The map.** Reserving address space is free; choosing it late is a migration. These numbers are a contract with every Pod already in the field.

```
0x000000  firmware image, grows up   (~29 KB today, bounded at 4 MB)
0x400000  ... slack, unassigned ...
0x800000  blob region, ~8 MB          RESERVED, NOT BUILT
0xFF0000  settings, 64 KB             journalled, 16 sectors x 16 slots (§9.5)
0xFFFFFF  end of flash
```

**The image budget is two slots** since the firmware-update work (§10), built 2026-10-03 in firmware 0.6.0 and in `flash_layout.h`. A Pod still on the single-image layout above moves to this one at its first update (§10.4). Nothing that is a contract moves:

```
0x000000  partition table (8 KB)
0x002000  slot A, 2040 KB
0x200000  slot B, 2040 KB
0x3FE000  ... end of the 4 MB image budget ...
0x800000  blob region                 unchanged, unpartitioned
0xFF0000  settings                    unchanged, unpartitioned
```

The image ceiling halves to ~2 MB per slot (~390 KB today), and the post-build bound check is the slot size. **XIP reads of the settings and blob regions need one addition**, built in `storage/xip_map.c`: from a slot, the boot ROM maps only that slot (§10.3).

Two guards keep this honest, because "reserved" is otherwise only a word. `_Static_assert`s in the header catch a region that overruns its neighbour or the end of flash — one of them (`POD_FLASH_WRITABLE_END <= PICO_FLASH_SIZE_BYTES`) fails the compile outright if the board header ever stops being picked up, which makes the 16 MB a *proof on every build* rather than something to re-verify. And a post-build check (`cmake/check_image_bounds.cmake`) fails the build if the image grows past the blob region, since the linker knows nothing about any of this and reserved-by-convention is exactly how such regions get quietly stomped.

**Three layers**, with everything hazardous concentrated in the bottom one:

- `storage/flash_raw.c` — the only caller of `hardware_flash`. Built on the SDK's `flash_safe_execute` (`pico_flash`), which owns the cross-core lockout; hand-rolling that was the piece most likely to be got subtly wrong. Its surface is deliberately **one sector per call**, never "write this blob" — see §3.4 for why that granularity is the safety property. It refuses any offset outside the writable regions, so the executing image is unreachable from here by construction, and it stages into a RAM buffer because a source in flash is unreadable while the erase runs (a `const` array is exactly such a source).
- `storage/settings_store.c` — an append-only **journal** of fixed-size slots across the whole region (§9.5), each holding a complete record with a sequence number and a CRC32. The highest valid sequence is live. There is deliberately **no separate "active slot" marker**: a third location is a third thing to keep consistent, and the failure it would introduce (marker updated, record not) is the one this scheme exists to avoid. A torn write leaves a record whose CRC fails and which the scan skips, so the previous one stays live and correct.
- `pod_settings.c` — live values, clamping setters, dirty flag. Clamps rather than rejects, for `tunables.c`'s stated reason: these will be fed from off-device and an out-of-range value should degrade to something workable. Brightness has a floor of 5 specifically because 0 is a black panel, indistinguishable from a dead device, with no way left to interact and fix it.

**A flash write freezes the whole device, and that is the shape of the hardware rather than a defect to engineer away.** The other core is parked by the lockout, so it renders nothing and beats nothing; the writing core cannot service interrupt handlers living in flash, which includes TinyUSB's. Three consequences:

- **An established link pauses but does not break** — confirmed on hardware, see §9.4. An unserviced endpoint is NAKed by the controller with no CPU involvement, so the host retries next frame and nothing is lost.
- **Enumeration is the exception, and it is fatal** — also confirmed, the hard way (§9.4). EP0 bring-up has deadlines that an interrupt endpoint does not.
- **The watchdog tolerates it** at one sector per lock, with measured margin (§3.4).
- **The display freezes too.** Invisible at 54 ms. A future multi-sector blob write must draw anything it wants to show *between* calls, not during one.

**Commit policy: lazily, on settings-panel close.** RAM is truth and flash is the durable backup — a changed setting takes effect immediately from the in-RAM value, and reaching flash is a separate, deferrable act. Panel-close beats any idle heuristic: the user has demonstrably finished, the settings panel is not the audio control so no bracket is in flight, and the screen transition masks the stutter. It also collapses a whole dragged slider into one write, which is what §9.1's endurance rule asks for. Accepted consequence: a power cut between changing a setting and closing the panel loses that change — strictly better than writing during interaction. The commit **must run on Core 0**, since it parks Core 1 and a core cannot park itself; a change originating in the UI therefore crosses to Core 0 as a request rather than writing flash where it happened.

**The blob region is reserved and deliberately not built.** There is no confirmed blob: fonts, string tables, themes and icons are all compiled into the image (a new language means a firmware update, accepted — adding one is a translation-and-review release event anyway, and the alternative costs a bank pair, a Service-side packaging step and a Nexus screen to deliver ~600 bytes), and Service-owned calibrations are live-pushed and never persisted (§9.1). The firmware-update staging area once expected to dominate its sizing will not live here: updates are written into the image budget's second slot by the boot ROM's loader (§10), not staged by the firmware. When it is built, the shape is two banks written whole — §9.2's never-deltas rule means the region can be written the same way, with no filesystem allocator to do anything — plus a validity tag the Service vouches for, so a cached set is **inert until re-authorized** rather than being a copy of someone else's truth, and plugging into a different PC is safe by construction. LittleFS is the alternative worth revisiting only if blobs ever become individually replaceable rather than one pushed set.

### 9.4 What the hardware said

Validated 2026-09-20 with a temporary compile-gated harness (`-DPOD_FLASH_STRESS=ON`) that swept the **entire 8 MB writable region** — 2048 sectors written with a pattern keyed to the sector index, 2048 verified, then 600 journal saves — plus a read-only build (`-DPOD_SETTINGS_READOUT=ON`) that showed the loaded settings on row 8. It existed because the whole hazardous half of §9.3 was code that merely compiled.

**Both are deleted**, per §7's brick convention, now that everything below is answered. The default build was byte-identical with and without them throughout, and is byte-identical again after their removal — 29,160 bytes — which is the evidence they were genuinely zero-footprint rather than merely intended to be. `pod_flash_raw_commit_sector` went with them: the journal uses the erase and program primitives separately, so it had no caller left.

**Confirmed:**

- 2048 commits, **zero errors** — `flash_raw`, the layout constants, the bounds check and the addressing are all correct against real silicon. The pattern depends on the sector index, so a sector written to the wrong place would have failed rather than passed.
- The **A/B settings record round-trips**: written to blank flash, reloaded from the medium, values matched.
- **Zero watchdog reboots** across ~4000 consecutive lock acquisitions (§3.4).
- **One commit costs 54 ms** — erase, 16 page programs and the lockout negotiation together. The figure §9.3 was designed against was remembered, not measured; this replaces it.
- **An established link survives continuous writing.** The session stayed up throughout, and re-handshaked to `ACTIVE` *mid-sweep* after a deliberate `ServiceStopping`.

**The finding that was not in the design, and it cost a debugging session:**

> **A flash write during USB enumeration prevents enumeration.** The device fails to appear at all — Windows reports "Device Descriptor Request Failed" — and no amount of later recovery helps, because the host has already given up.

The asymmetry with the result above is the useful part, and it is not about how long the freeze is. EP0 bring-up is a tight multi-stage sequence with hub-driver deadlines and a limited retry budget; an interrupt endpoint has no deadline at all, only latency, because a NAK costs nothing and the host polls again in 1 ms. So the rule is not "writes disturb USB" but:

> **Never write flash during enumeration or bring-up. Once the link is established, writes degrade latency rather than breaking anything.**

Fortunately that matches the feature's shape — a commit happens when a human closes a settings panel, minutes after enumeration ended — so **no runtime gate is shipped**. A gate that never fires would be untested code in the path of the operation that most wants to stay simple.

**The one case that will need it, noted here so it is not rediscovered the hard way:** a layout migration (§9.1's version tag) reads the old record *at boot*, translates and writes the new one — a write in exactly the window that fails. Today a version mismatch falls back to defaults and writes nothing, so the hazard is latent. Whoever implements a real migration must defer the write until `tud_mounted()`, or until enough time has passed to conclude no host exists at all — a Pod on a charger never mounts and must still be able to persist. The same applies to any future firmware-update flow, which root `CLAUDE.md` §5.3's pause protocol should state explicitly rather than leave to luck. Recorded in `pod_settings.h` beside `pod_settings_commit()`.

**Also learned, about testing rather than the firmware:** the harness originally started the sweep at power-up, which made every boot starve its own enumeration — so replugging could never recover the device, and only BOOTSEL could. A test whose failure mode is "the thing under test can no longer be reached" is a bad test. It now waits for the link, and it records its own phase timings rather than requiring someone to read a panel at the right instant.

**Note on scope:** the sweep and verify results above were first produced against the *pre-journal* store, which erased a 4 KB sector on every save. The journal (§9.5) has since been through the same harness and passed — see §9.5's closing paragraph.

**Outbound traffic during writes — measured 2026-09-20, and it produced the one result that changes a design rule.** Twelve injections fired by hand across a running sweep came back as **twelve complete brackets**. Nothing dropped: a TX-queue drop would have punched a hole in one, and row 6's `DRP` stayed at zero. `ResyncRequests out 0`, no pre-handshake orphans, no in-flight filter races.

But the **latency** is the finding. `ChangeStart` → `VolumeChanged` took **203–610 ms**, against the ~1 ms §2.8 measured as healthy. The cause is structural rather than incidental: Core 0 commits a sector every loop iteration and `flash_safe_execute` parks Core 1 for each one, so Core 1 executes only in the microsecond slivers between commits — and an injection needs several of its loop iterations to cross over, be replayed, and cross back.

Nothing was lost, only delayed, which is the rings and the hardware NAK behaving exactly as designed under a load far past anything real. The consequence to keep:

> **Continuous writing starves Core 1.** Irrelevant to a settings commit, which is one 54 ms park at panel close. **Decisive for a future multi-sector blob write**, whose UI must not be interactive — it can show progress between sectors (§9.3), but a control it offered would respond half a second later.

Two caveats on this run. Heavy *inbound* pressure was never applied (the bench's `external` feed was not started), so inbound rests on the twelve `SetVolume` frames that did arrive and were acted on mid-sweep — it works, but lightly exercised. And the bench reported 12 continuity "violations" which are **not** a Pod fault: its rule expects 800-unit volume steps, the delta size of the interaction simulator deleted in `cd96cc5`, whereas an injection carries an absolute target. `tests/Auris.PodTestBench`'s invariant needs updating to match how volume actually changes now.

### 9.5 The settings journal

Built 2026-09-20, replacing the two-fixed-record store §9.3 originally described. Geometry and the invariant live in `storage/settings_store.c`; this is the reasoning.

**Why a journal.** NOR flash is asymmetric: programming can only clear bits, and setting them back requires an erase whose granularity is the **4 KB sector** — there is no page erase, and the part's smallest erase command confirms it. Writing a record to a *fixed* address therefore costs a 4 KB erase for 24 bytes of payload, every single time. Appending into a slot that is still erased costs no erase at all. Only the save that lands on the first slot of a sector pays for one, because reaching that slot means the previous save filled the sector before it.

**The invariant everything rests on:**

> **A slot boundary must always coincide with an erase boundary.**

If a record straddled a sector boundary, erasing one of those sectors to reclaim its old records would destroy part of a record living in the other, unrecoverably. That is a correctness failure, not an inefficiency — it breaks the guarantee the whole scheme exists to provide.

**Power-of-two slots are what make that impossible rather than merely forbidden.** They tile 4096 exactly, so slot *n* always begins and ends inside one sector and the last slot of a sector ends precisely on its boundary. A three-page slot would fit five times and leave a ragged page that a sixth record would spill out of — safe only while someone remembers to check. Same move as §2.3's one-transfer-one-frame rule: prefer a shape that cannot express the bad state over a guard that has to notice it.

**One record per page**, for two reasons beyond tiling. Page programming is internally buffered, so an interrupted program can leave a whole page indeterminate — with two records sharing a page, a power cut could take the previous *good* record down with the new one, whereas separate pages cannot damage each other. And some NOR parts limit how many times a page may be programmed between erases; one program per page, ever, is safe on any part without needing to know what this one specifies. Packing several records per page would multiply an endurance figure already around 25 million saves, so there is nothing to buy.

**Current geometry** (asserted at compile time, since the record size *selects* the slot size and so the entire on-flash layout — a field added or padding introduced would silently move every slot and read as "settings reverted to defaults"):

| | |
|---|---|
| Record | 24 bytes (8 of payload) |
| Slot | 256 B — one page |
| Slots per sector | 16 |
| Sectors | 16 |
| Total slots | 256 |
| Erases per 256 saves | 16 |

**The cost is bimodal, not averaged.** 15 saves in 16 are a page program; the 16th is an erase plus a program. There is no such thing as a cheap-on-average save — "1/16 of an erase" describes amortised wear, never an individual write. Two consequences worth stating: the occasional save still costs a full erase, so **journalling does not remove the never-write-during-enumeration rule** (§9.4) — it makes the expensive case rarer and less predictable, which is arguably harder to reason about than a uniform cost. And if the spike ever matters, the fix is to erase the *next* sector during idle rather than at the moment of the next save, so no user action ever pays for it. Not built; the trigger for building it is a real complaint, not a hypothetical one.

**Safety measures, each closing a specific hole:**

- The erase that reclaims a sector can never touch the sector holding the live record, guaranteed by advancing exactly one slot at a time and by the region having ≥2 sectors (asserted). This holds across the wrap from the last slot back to the first.
- A **read-back verify** after programming: re-read through XIP and re-validate before believing it. Programming only clears bits, so a slot that was not genuinely erased would store something other than what was asked for and report success. Failing this is safe rather than destructive — the new record never becomes live, the old one is untouched, and the caller is told so the values stay dirty in RAM.
- `flash_raw`'s program primitive refuses a write that would cross a sector boundary, rather than trusting callers to respect the invariant.
- A record written by a different `POD_SETTINGS_LAYOUT_VERSION` is treated as absent, not reinterpreted. It sits in flash, ignored, until its sector comes round in the rotation.

**Deliberately not implemented: records larger than a sector.** Slots would then have to become whole *sectors*, sector-aligned and rounded up; journalling stops helping entirely because there is nowhere left to append, and every save erases. A `_Static_assert` fires if the record ever grows that far. It is untested code for a case a factor of ~500 away at 8 bytes of payload — and a settings record approaching sector size is the signal that this is no longer settings but a blob, which §9.3's blob region already exists to hold.

**Validated on hardware 2026-09-20.** The harness performs **600 consecutive saves** — more than two full wraps of the 256-slot region — each writing values unique to its iteration, then fully reloading from flash and comparing. Zero errors, and the whole phase took a couple of seconds.

The uniqueness is what gives it teeth: a journal that returned a *stale* record — wrong slot, mis-read sequence, newest write missed — would still hand back something self-consistent with a valid CRC. Only a value that could not have come from another iteration catches that. It also runs *after* the sweep, so the region starts full of the sweep's pattern rather than erased, meaning every sector's first save genuinely had to erase before it could program instead of finding blank flash and skipping the path under test.

So all three previously-unexercised paths ran, repeatedly: **the erase at a sector boundary** (~37 times), **the wrap from the last slot back to the first** (twice), and **the read-back verify** (600 times). Each reload also re-ran the full boot scan against a progressively filling region.

One incidental result: `C` stayed at **54 ms** after `flash_raw` was split into separate erase and program locks. The extra lockout negotiation that split introduced is not measurable at this resolution, so the safer granularity cost nothing.

**Persistence across power loss and across a firmware update: confirmed 2026-09-20.** The harness left its last record behind deliberately; a build that only *reads* settings (`-DPOD_SETTINGS_READOUT=ON`, row 8) was then flashed over it, which is simultaneously a power cycle and an image replacement. It read back `T599 B28 O3 L97` — exactly the values the 600th save wrote.

The idle timeout is the load-bearing field here, because the harness makes it unique per save. `T599` says the **latest** record was selected, not merely that *a* valid record survived — a journal that returned a stale-but-valid record would have shown a different number with everything else still looking plausible. So the live-record scan is correct after a cold boot against a nearly-full region, which is the one condition the in-session reloads could not reproduce.

It also confirms §9.1's assumption that a UF2 flash erases only the sectors the image covers, leaving the reserved region intact. That had been reasoning since the layout was designed.

Two conditions attached to the design, both about failure rather than function:

- **The handshake path must not depend on it.** The calibration push happens after the link is fully established and the initial `StateSync` has gone out, so a failed or incomplete transfer degrades to "the Pod runs on defaults" rather than "no session". Defaults are always sane, so this is a cheap safety net — and the handshake path has already lost its reply twice (§2.4, §2.7), each time to something queued in front of it. It does not need a Bulk state machine added to it.
- **The pause protocol needs its dead-host timeout designed in from the start.** A host that opens a Bulk session and dies mid-transfer must not leave the Pod holding normal flow forever. Firmware updates no longer use Bulk (§10), so calibration is now its main user and this is a routine-operation concern. It composes with §16.5's existing stall detection rather than needing a new mechanism.

**Consequence, stated plainly: no calibration transport exists until the Bulk channel and its pause protocol do.** The tunables in §9 stay defaults-only until then. Nothing needs tuning today, so this costs nothing — but it should not look imminent.

## 10. Firmware Update

Decided 2026-10-03; **the Pod side is built and hardware-confirmed the same day, firmware 0.6.0** (§10.6 for what was checked). The cross-cutting contract is root `CLAUDE.md` §5.7; the Service side is `src/Auris.Service/CLAUDE.md` §23, not built yet. The design was measured on a real Pod in three spikes (branch `spike/pod-firmware-update`, commit `c6859d5`: test firmware in `tools/debug/fw-update-bootsel` and `tools/debug/fw-update-tbyb`, the run-by-run notes in `docs/clipboard/nexus-firmware-update.md`).

### 10.1 The decision, and the options it beat

The image is delivered by the **RP2350 boot ROM's USB loader** (PICOBOOT) and written into the **inactive one of two A/B slots** as a **try-before-you-buy (TBYB)** image. Three shapes were compared:

- **Loader only, today's single-image layout.** Works with no firmware change. A failed transfer is harmless, but an image that writes fine and then crashes, or never reaches USB, can be recovered only with the BOOTSEL button and a manual flash.
- **Loader + A/B + TBYB — chosen.** The same transfer, plus automatic recovery from a bad image. Costs the firmware work below and a one-time layout migration that turned out to be an ordinary update (§10.4).
- **Auris writing its own inactive slot, image streamed over the Bulk channel.** Everything the chosen shape needs plus the Bulk channel and its pause protocol on both sides, firmware-side flash writing at ~54 ms of whole-device freeze per sector (§9.3, ~5 s for today's image), and a writer that can itself be broken instead of one in ROM. Its one gain — the Pod never leaves USB — is covered by the loader keeping the Pod's serial (§10.2).

### 10.2 Entering the loader

`rom_reset_usb_boot(0, 0x01)` (bit 0 disables the mass-storage drive) reboots into the loader with no button. Measured: it enumerates as `USB\VID_2E8A&PID_000F`, "RP2350 Boot", bound to WinUSB by Windows itself, no drive letter, **with the same USB serial as Auris** (the chip's unique ID) — so Service matches the loader to the Pod it just commanded. The physical button stays the last-resort recovery, as today.

**It is triggered by one Service command, `EnterLoader`** (root §5.7; no payload, pinned, `src/Auris.Service/CLAUDE.md` §16.1). On receiving it the Pod:

1. leaves whatever it shows, ignores touch, and draws the *updating* screen — a status icon with text (the text says not to unplug);
2. **waits until that frame is completely on the panel** — rendering done and the last transfer to the display finished. The display is updated in partial chunks (§4.2), so rebooting earlier could freeze a half-drawn frame;
3. sends `EnterLoaderAck`, lets that frame leave the endpoint, then calls `rom_reset_usb_boot`.

As built: Core 0 moves the link to `POD_LINK_UPDATING`, which ignores every later frame and bus event. Core 1 sees it in its snapshot, builds the screen on LVGL's system layer — above the main screen and the settings panel, so neither needs to know — renders it at once (`lv_port_render_now`, which returns with the bus idle), and stops servicing LVGL, so no touch is read and nothing is mid-transfer at the reboot. It reports `POD_INTENT_LOADER_READY` on the intent ring, and Core 0 acks and reboots; the ack's delivery is waited for up to the stall timeout (§2.7). Lifting idle dimming is the only brightness change: the screen shows at the user's own brightness. Files: `src/ui/updating_screen.c`, `control_link.c` (`enter_loader`), `core1/core1_main.c`. The icon is Material's `downloading` (`AURIS_ICON_UPDATING`, 128 px); the label sits where every status label does (`ui/status_layout.h`, top edge 57 px below centre, growing downwards; positions judged on the panel by the user). Measured: the ack arrives within a millisecond of `EnterLoader`, the loader appears ~0.8 s later with the Pod's serial and no drive, and the *updating* screen stays on the panel for as long as the Pod is in the loader.

**The command must be handled in every state, including an incompatible session** (root §5.6): its message ID and layout never change, and the firmware accepts it whatever `protocol_version` the session negotiated. An incompatible Pod is precisely one Service needs to update.

A boot ROM entered because no bootable image exists (an interrupted write, §10.4) comes up with its drive enabled; Service does not care, it uses the PICOBOOT interface either way.

### 10.3 Running from a slot: address translation

The boot ROM runs a slot through the QMI's address translation: XIP window 0 (`0x10000000`) is mapped onto the slot, so the same image, linked at `0x10000000`, runs from A or B unchanged. **It sets the other three 4 MB windows to size 0**, so every XIP access outside the running slot is a bus error. Measured:

| Booted from | ATRANS0 | ATRANS1–3 |
|---|---|---|
| Slot A | base `0x002000`, size `0x1FE000` | size 0 |
| Slot B | base `0x200000`, size `0x1FE000` | size 0 |

That breaks Auris as it is: `settings_store.c` reads records through `XIP_BASE + 0xFF0000`. Loaded into a slot unchanged, Auris hard-faulted before the display or USB came up. **The fix is to restore ATRANS3 (and ATRANS2, for the blob region at `0x800000`) to their one-to-one reset values early in boot and invalidate the XIP cache** (it is virtually addressed). Measured: `qmi_hw->atrans[3] = 0x04000C00` plus `xip_cache_invalidate_all()` made an XIP read of `0xFF0000` byte-identical to a raw flash read, from slot A and from slot B. Writes are unaffected: `flash_raw.c` uses physical offsets, which do not go through the translation. Harmless in the flat layout, where those windows already are one to one.

Built as `storage/xip_map.c`, called first thing in `main()`, and again after the confirm (§10.5). Hardware-confirmed: Auris boots from either slot; a settings save made from a slot reads back and survives a reset, so the remap survives the SDK's flash routines leaving and re-entering XIP.

### 10.4 The one-time move to slots

Every Pod moves once from the single image at `0x0` to the A/B layout, through the loader alone: Service writes the partition table (8 KB at `0x0`), then the image into slot A. Every interruption point tested ended either in the old layout or in the loader, retryable, never needing the button — **provided the slot's first sector is erased first and written last**:

- Cut right after the partition table: no bootable image, the boot ROM came up in the loader by itself (~1 s); a retry completed the move.
- Cut half way through Auris written front to back: **the Pod was stuck** — nothing on USB, button needed. The boot ROM started the half image. The same cut on an 8-sector test image did not do this; why it differs is not understood.
- The same Auris cut with the first sector (which holds the `IMAGE_DEF` that makes a slot bootable at all) erased first and written last: back in the loader by itself (~1 s). This rule applies to every slot write, not only the migration (`src/Auris.Service/CLAUDE.md` §23.3).
- A TBYB image that hangs during the move, with no other slot to fall back to: the boot ROM's watchdog fired and the Pod came up in the loader after 17.8 s.

`pico_hash_binary` (an image hash the boot ROM checks) made no difference in these tests and is not part of the plan.

The layout is built: `pt.json` beside `CMakeLists.txt` describes it (A at `0x2000`, B at `0x200000`, 2040 KB each, B linked to A), `storage/flash_layout.h` carries the same numbers with static asserts, and every build emits `pt.bin` (the 116-byte table block Service writes at `0x0`) and `pt.uf2` beside the image. The post-build bound is now one slot, 2088960 bytes; today's image is 18% of it. On hardware, a partition table written at `0x0` by picotool read back as intended and Auris booted from both slots.

### 10.5 TBYB, and when Auris confirms itself

Auris is built as a TBYB image (`PICO_CRT0_IMAGE_TYPE_TBYB`). After Service reboots it with `FLASH_UPDATE` naming the new slot, the boot ROM gives it one try with a ~16.7 s watchdog armed; Auris keeps it by calling `rom_explicit_buy`. Measured:

- Not confirmed → the next reboot runs the previous slot.
- Confirmed → kept across reboots, and the boot ROM boots the confirmed slot from then on.
- **The other slot is not reliably erased.** The SDK documents the ROM's buy as erasing the other slot's first sector **only when the new image is a version downgrade**. The spike saw `OTHER_ERASED`, and one bring-up confirm erased it too, but six consecutive confirms in alternating slots (2026-10-03) all left the other image in place. Service never relies on either outcome (`src/Auris.Service/CLAUDE.md` §23.3).
- Hangs before USB → reset after ~17 s, previous slot.
- Starts its own watchdog first (as Auris does, §3.4), then hangs → reset by that watchdog (2 s in the test), previous slot. An unconfirmed TBYB image is never chosen on a normal boot, so the fallback holds whichever watchdog fires.

**Manual installs, checked 2026-10-03.** Development and the beta release notes install by dragging the `.uf2` onto the BOOTSEL drive (§7, §7.1). Both layouts work with the TBYB image: on a Pod with the partition table, the boot ROM wrote it into the inactive slot by itself; on the single-image layout (no partition table) it went to `0x0`. Either way the image got its trial boot, confirmed after the handshake, and kept booting after a normal reboot.

**The confirm, as built**: `pod_image.c` checks the boot info for a pending buy (`BOOT_TBYB_AND_UPDATE_FLAG_BUY_PENDING`; every other boot does nothing) and calls `pod_flash_raw_buy_image()`, which passes `flash_raw.c`'s 4 KB sector buffer to the ROM as its work area. The first `StateSync` of a session triggers it, which Service sends only once it has accepted the handshake. It runs from `control_link_poll`, outside `tud_task()`, like every flash write here. **The trap**: the SDK's `rom_explicit_buy` already takes the cross-core lockout itself (`flash_safe_execute`). Called from inside another `flash_safe_execute`, the nested lockout waits, with no timeout, for a Core 1 already parked with its interrupts off. During bring-up that wedged the Pod on most confirms, sometimes beyond the watchdog's reach, and it was misread at first as an XIP, clock and watchdog problem. The plain call works: six of six confirms in alternating slots.

**When Auris confirms itself: after its first successful handshake with Service** (user, 2026-10-03), so an image that boots but never talks to Service also falls back. The other candidate, "main loop reached", would not cover that case. To revisit only if the implementation turns up a problem with it. One consequence is known and accepted: Auris replaces the boot ROM's trial watchdog with its own early in boot (§3.4), so the trial has no deadline — an unconfirmed image runs until it confirms or resets. If Service is gone before the handshake (it is the updater, so this means it crashed or was stopped mid-update), the new image keeps running unconfirmed and the next reboot returns to the previous firmware; Service then sees the old `FirmwareVersion` and the update can simply be offered again.

### 10.6 What the work consisted of (built 2026-10-03, firmware 0.6.0)

- ATRANS2/ATRANS3 remap early in boot (§10.3).
- The A/B layout in `flash_layout.h`, the partition table built with the image (`picotool partition create`), and the post-build bound tightened to a slot (§10.4).
- TBYB build and the confirm call (§10.5).
- The `EnterLoader` command and the *updating* screen (§10.2): a new icon glyph through `tools/icon-gen/`, and the text through the string tables. No booted-slot report is needed — Service reads the slots through the loader (`src/Auris.Service/CLAUDE.md` §23.3).
- The firmware version declared as standard binary info (`pico_set_program_version`, parsed from `src/pod_version.h` by `CMakeLists.txt`), so Service can check a staged image is the version it was asked to install (`src/Auris.Service/CLAUDE.md` §23.5). Added with the Service work; picotool shows it too.
- **All of the above ships in one firmware release, 0.6.0.** Then only two kinds of Pod exist in the field (§10.7): legacy ones, and ones that have every piece. A Pod that has the command therefore also has the updating screen and the address-translation fix, and the single-image layout survives only until each Pod's first update.

Verified on the Pod with picotool standing in for Service's loader client, and `tests/Auris.PodTestBench` for Service. The bench gained `enter-loader`, and `--reject-handshake`, which answers every handshake with `HandshakeRejected` so a trial image never confirms. What was checked:
- `EnterLoader` from an accepted session and from a rejected one;
- the move onto the slots, done by hand;
- a trial image that is never confirmed falling back to the other slot;
- six update-and-confirm rounds alternating A and B, each surviving a reboot;
- a settings save from a slot;
- drag-and-drop installs in both layouts.

### 10.7 Pods already in the field

Service updates every Pod it can, best effort (root §5.7, `src/Auris.Service/CLAUDE.md` §23.4):

- **Legacy firmware (up to 0.5.0)**: no command, single-image layout, no updating screen. It cannot be told to enter the loader, so the user does it — BOOT + RESET, or holding BOOT while replugging — prompted by Nexus. Service then migrates it to the slots and writes the new image. The display shows whatever it last showed: the normal interface frozen (BOOT + RESET), or black (replug). Accepted: it happens once per Pod.
- **Firmware with the command, single-image layout**: exists only between the first updatable release and that Pod's first update; Service migrates it as part of that update, with the updating screen.
- **A Pod whose image never starts**: the same button path; Service recognises the loader by its serial.
