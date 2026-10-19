# 2. USB Transport & Enumeration

Decided and hardware-confirmed **2026-09-18**, superseding the composite design this section carried on 2026-09-17. Every claim below was verified on real hardware against a real Windows install, one variable at a time, on standalone firmware projects that held nothing but the descriptors (no application logic, so a rejection could only be the descriptors' fault). This section keeps every shape tried, its exact byte layout and its result, failures included, because the previous round of knowledge was lost when a working brick was deleted after being "written up" and the prose kept the structure but not the arithmetic.

**How this was learned, and the two process lessons it left.** A 2026-09-17 bisection (one variable at a time, every result real) concluded that driverless WinUSB needs a composite device, and the Pod became composite. The firmware written from that prose then failed with `Code 10`, because the working brick had been deleted after being "written up" and the prose kept the structure but not the length arithmetic (§2.2). On 2026-09-18 all three MS OS 2.0 shapes were retested with correct lengths and the composite conclusion was disproven — the tests had only ever tried the two shapes that fail on a single interface. So: **keep a working reference, not only a description of one** — Pod's own `src/usb_descriptors.c` and `src/auris_link.c` are that reference now, and this section records the counter-examples with their byte counts — and **record what was observed under which conditions, not the generalisation drawn from it** — both wrong conclusions here had been labelled "hardware-confirmed". Also rejected on the way: a bundled/signed INF install via Auris Setup (against [root §2](../../CLAUDE.md)'s no-driver-install goal), and the IAD-grouped composite (below).

## 2.1 Device shape: ONE vendor-class interface carrying FOUR endpoints

**Decided 2026-09-18, hardware-confirmed end to end.** Auris Pod enumerates as a **single, non-composite vendor-class interface with four endpoints** — an Interrupt pair (Control) and a Bulk pair (Data) — presenting as **one device node** in Device Manager. No composite parent, no `MI_00`/`MI_01` children, no `usbccgp`, no IAD.

This supersedes both earlier designs: the single-interface/single-channel sketch in [root §5.3](../root/05-interoperability.md), *and* the composite two-interface shape this section previously specified. It was first confirmed on a loopback-only prototype firmware (every OUT packet echoed on the matching IN endpoint): one device node, `Status: OK`, service `WINUSB`, all four pipes enumerated and both channels round-tripping data, from an unelevated shell.

**Device-level descriptor fields that are load-bearing**:

- `bcdUSB = 0x0210`. Below `0x0210` Windows never requests the BOS descriptor, so the MS OS 2.0 path is never even attempted. This is a hard gate, not a nicety.
- `bDeviceClass = 0xFF`, subclass and protocol `0x00`. A single vendor-defined function. (The composite shape used `0x00` instead; that value is what routes a multi-interface device to `usbccgp`.)
- `bNumInterfaces = 1`, `bNumEndpoints = 4` on the one interface descriptor.
- `iSerialNumber` must resolve to a real string — see §2.4. Windows falls back to a hub/port-derived instance ID when it can't get one, which is itself a useful failure signal (§2.2).

**Two things that were believed to be requirements and are not** (both disproven on hardware 2026-09-18, after driving a real architecture decision for a day):

1. **Composite is not required for driverless WinUSB binding.** The deciding variable is the MS OS 2.0 descriptor *shape*, not interface count (§2.2).
2. **Composite is not required for multiple channels.** A single interface may carry as many endpoints as the hardware allows, and WinUSB exposes every one of them as a pipe on one handle. A host calls `WinUsb_Initialize` once and addresses pipes by id.

**Why this shape rather than composite, given both work.** One device node is the visible outcome the user wanted. The deciding technical argument is asymmetric future cost: adding *endpoints* to an existing interface is invisible to the host and keeps one node, whereas adding an *interface* later makes the device composite — more nodes, a different MS OS 2.0 shape, and a changed hardware-ID footprint on every already-deployed Pod. Declaring both channels now costs nothing at runtime (unused endpoints sit idle) and means the descriptor set never has to change again. Composite remains a valid fallback (two ungrouped vendor interfaces, `bDeviceClass = 0x00`, `CFG_TUD_VENDOR` equal to the interface count, one Function Subset Header per interface with the lengths in §2.2), but choose it only if separate child devices are actually wanted.

**On the earlier IAD finding**: an IAD-grouped composite variant (`bDeviceClass = TUSB_CLASS_MISC`, one Function Subset Header covering both interfaces) got Windows to select `usbccgp`/match `USB\COMPOSITE`, but `usbccgp` then failed to start (`Code 10`, `STATUS_UNSUCCESSFUL`) before any child device was created. That result stands, but its interpretation never separated the IAD from the descriptor-shape difference that accompanied it, and it is now moot for Pod. Do not cite "IAD is broken on this machine" as established.

## 2.2 MS OS 2.0 descriptor set — the shape rule, and the length rule

Two independent traps live here. Both fail *silently*: the firmware builds, the device enumerates, and Windows simply declines to grant WinUSB.

### The shape must match the device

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

### Nested lengths include their own header

Every `wSubsetLength`/`wTotalLength` counts its own header bytes as well as its children's. Pod's current shape has no nested subsets, which removes most of the exposure — but the rule must survive in this document, because the 2026-09-17 composite firmware was destroyed by it: three of four lengths omitted their own headers while the outermost total stayed correct, so the file's `TU_VERIFY_STATIC` on total size still passed and the build looked clean. Windows fetched the set, rejected it, and the device showed `Code 10`.

**Compute every length from named constants; never write a literal.** A total-size assert structurally cannot catch inner lengths that are wrong in compensating ways — that is exactly how this class of bug hides. (For the record, the composite shape's correct values were: Control function subset `160` = 8 + 20 + 132, Data function subset `28` = 8 + 20, configuration subset `196` = 8 + 160 + 28, set header `206` = 10 + 196.)

### Byte-level details that are easy to get wrong

- **`dwWindowsVersion = 0x06030000`** (Windows 8.1). This is the *minimum* version the set applies to, not a target.
- **Registry property name length is 42** — `"DeviceInterfaceGUIDs\0"` is 21 UTF-16 code units × 2 bytes. The trailing NUL is counted.
- **`wPropertyDataType = 7` (`REG_MULTI_SZ`)**, so the data needs **two** terminators: one NUL ending the GUID string, one NUL ending the list. Pod's data length is 80 = 76 (38-char GUID × 2) + 2 + 2.
- **The GUID string includes braces and is UTF-16LE**: `{C8DDAAA3-A0C3-4218-BA77-56904F1DAAF7}`, matching `PodIdentity.DeviceInterfaceGuid` (`src/Auris.Contracts/Protocol/PodIdentity.cs`). This GUID and the VID/PID are duplicated by hand on both sides, not generated — [root §5.4](../root/05-interoperability.md)'s generator covers control-channel messages only — and a mismatch is silent: the Pod enumerates and binds WinUSB, and Service simply never discovers it, since discovery is keyed on the GUID (inferred from the discovery path 2026-09-21, not provoked on hardware).
- **Never request idle (selective) suspend.** No `DeviceIdleEnabled` registry property, or anything like it, may be added to this set (decided 2026-10-02). WinUSB suspends a device on its own while the PC is awake only when the device opts in this way; the power plan's "USB selective suspend" setting does not override that. A Pod is a control the user reaches for at any moment, so it must never be put to sleep under them. Today the set declares only the compatible ID and `DeviceInterfaceGUIDs`, and the Pod's `Device Parameters` key on the dev machine has no `DeviceIdleEnabled`. A suspend the Pod does see means the PC is asleep or the device disabled (§2.7).
- **If a Configuration Subset Header is ever used** (it is not, in Pod's shape), its `bConfigurationValue` field is a **zero-based index** — `0` for the first configuration, *not* the configuration descriptor's own `bConfigurationValue` of `1`.

### Diagnosing a rejection

The decisive signal is **whether `USB\MS_COMP_WINUSB` appears in the device's `CompatibleIds`** (`Get-PnpDeviceProperty -KeyName DEVPKEY_Device_CompatibleIds`). Present means Windows accepted the set and injected the compatible ID; absent means it fetched and *rejected* it, which points at the descriptor's own contents. The error code alone does not distinguish "rejected the descriptor" from "never looked". A secondary tell: a serial-derived instance ID (`USB\VID_1209&PID_4155\0123456789ABCDEF`) means the serial string descriptor was read and accepted, whereas a port-derived one (`...\A&2648020B&0&8`) means Windows fell back to hub topology and enumeration broke early.

Other readings: `Code 28` = no driver matched; `Code 10` = matched but failed to start; a Kernel-PnP "configured" event with no following "started" event means it never started. A composite parent can look perfectly healthy (`usbccgp`, `USB\COMPOSITE`) while the WinUSB grant is wrong — composite routing and the grant are independent mechanisms, and only the grant reads MS OS 2.0. **Don't ship runtime-compiled P/Invoke in a script** (`Add-Type` C# hitting `winusb`): antivirus flags the random unsigned assembly on sight and the "access denied" looks like a sandbox problem — use a normal console project.

**Checking a build by hand.** What Windows thinks: for each `Get-PnpDevice` whose `InstanceId` is like `USB\VID_1209&PID_4155*`, read `DEVPKEY_Device_ProblemCode`, `_Service`, `_CompatibleIds` and `_HardwareIds`, plus the last minutes of the `Microsoft-Windows-USB-USBHUB3/Operational` and `Microsoft-Windows-Kernel-PnP/Configuration` logs; this needs no elevation. That Windows *bound* `winusb.sys` does not prove the pipes work: open the device the way Service does (`WinUsb_Initialize`, then `WinUsb_QueryInterfaceSettings` and `WinUsb_QueryPipe` over the endpoints) and expect the four pipes of §2.3. Service's own discovery log and the test bench ([pod §11](11-test-bench.md)) do this today.

**Clearing Windows' cached verdict.** Windows caches its driver-search result per hardware ID, so a corrected firmware can keep showing the old failure. With the Pod unplugged and from an elevated shell: remove every matching device node (`pnputil /remove-device <InstanceId>`), delete `HKLM\SYSTEM\CurrentControlSet\Control\usbflags\12094155*` (the key is VID, PID and `bcdDevice`), and check `C:\Windows\INF\oem*.inf` for a package naming `VID_1209&PID_4155` — there should be none; removing one (`pnputil /delete-driver … /uninstall`) is the one destructive step and is done deliberately, never by script. Then plug in again.

### Consequence for Auris Service: none

The single interface publishes `DeviceInterfaceGUIDs`, so Windows registers exactly one device-interface path per Pod under that GUID. Service's discovery-by-GUID ([service §9](../service/09-debug-bridge.md), `UsbPodDiscovery`) sees one path per Pod and opens it — the same code that worked against the composite shape, unchanged. Multi-Pod ([root §4.5](../../CLAUDE.md)) is unaffected: `winusb.sys` binds per device instance, so N Pods produce N nodes and N interface paths under the shared GUID, distinguished by serial. Nothing is installed per Pod, ever.

**Both channels are reached through that one handle.** `WinUsb_QueryPipe` enumerates all four pipes; Service selects by endpoint id and type rather than by opening a second device. The "first Interrupt IN/OUT pair" selection in `WinUsbPodTransport` does the right thing here — selection must be by endpoint *type*: the test bench's old "last IN/OUT seen" loop silently picked the Bulk pair ([service §22.4](../service/22-first-real-pod-run.md)). Device access also works **unelevated**, confirmed by running the loopbacks from an ordinary shell — relevant because Service runs as a least-privilege virtual account ([service §10.7](../service/10-security.md)).

## 2.3 Endpoint layout

One interface, `bNumEndpoints = 4`:

| Channel | Endpoint | Direction | Type | Max packet | Interval |
|---|---|---|---|---|---|
| Control | 0x01 | OUT | Interrupt | 64 bytes | 1 ms |
| Control | 0x81 | IN | Interrupt | 64 bytes | 1 ms |
| Data | 0x02 | OUT | Bulk | 64 bytes | 0 (ignored for Bulk) |
| Data | 0x82 | IN | Bulk | 64 bytes | 0 (ignored for Bulk) |

64 bytes is the Full-Speed maximum for both Interrupt and Bulk — not an independent choice, and not a coincidence relative to the 64-byte control-channel frame ([service §16.1](../service/16-pod-protocol.md)): the RP2350's on-chip USB PHY is Full Speed only (12 Mbps, no High Speed), so 64 bytes is the ceiling either way. 1 ms is TinyUSB's lowest-latency Interrupt polling interval.

**Channel exclusivity is a deliberate design rule, not a limitation**: when the Data channel is in use, Pod holds off other functionality until it completes (user's decision, 2026-09-18). That removes any concurrent-channel design problem — the two pairs are never active at once. Firmware updates do not use it; they go through the boot ROM's loader ([§10](10-firmware-update.md)).

**The Data channel as built (2026-10-12, protocol 5, firmware 0.12.0)** carries the tunables transfer; the contract is [root §5.3.1](../root/05-interoperability.md), the table and its rules [§9.2](09-runtime-tunables.md). In the firmware:
- `src/auris_link.c` moves one Bulk packet at a time each way (`auris_link_data_send`, an rx callback, a tx-done callback). There is no abort for a Bulk IN packet the host never reads: it stays in flight until read or a bus reset, and the next reply goes out behind it (Service skips a stale packet by its header and `seq`).
- `src/bulk_transfer.c` runs a transfer from header to reply: receiving, draining a refused one, replying; the idle timeouts `bulk_receive_timeout_ms` / `bulk_send_timeout_ms` (Pod tunables, 500 ms); a transfer opens only in an `ACTIVE` session with the bus up, and is dropped on a new session, a suspend or a reset. Deadlines are noticed on Core 0's wakes, so at most 500 ms late (the watchdog nudge).
- **Exclusivity is Core 0's, not the screen's.** `control_link.c` alone guarantees nothing leaves the Pod during a transfer. Core 1 learns of it only through the latest-value snapshot, so a transfer shorter than its read interval (the usual ~1 ms) is never seen there: no spinner, the panel stays open, a drag carries on locally and is re-aligned by the `StateSync` that follows. Accepted by the user 2026-10-13 (seen on hardware): the Pod just carries on, and the window in which input is ignored is too short to notice. A transfer during a render benchmark is harmless too: the bench ignores snapshots and sends nothing, and new tunables are adopted whole between ticks — only that run's timings are skewed.
- When Core 1 does see it, `pod_state.transfer_busy` makes the Pod not controllable and Core 1 shows the "Configuring…" view (`VIEW_TRANSFER`): the press in progress is cancelled with no release (`lv_port_cancel_press`), the mute button's press animation returns, the settings panel closes and commits (`settings_panel_dismiss`), and the status view's pull is blocked. `control_link.c` drops an open bracket without a `ChangeEnd`, swallows the rest of the gesture, and after the reply arms the post-`ChangeEnd` resync path: `resync_grace_ms` from a delivered echo, an immediate `ResyncRequest` on failure.
- Hardware-checked 2026-10-12 with the test bench sending raw Bulk transfers: a valid set adopted and clamped, an empty set, a duplicate key, an unknown kind, a bad CRC and a stream cut short each answered as designed; end to end with a dev Service over WinUSB on 2026-10-13. End to end with a person on 2026-10-13 (dev Service and Nexus, then the bench): overrides felt and cleared; a save mid-drag left Pod and Service agreeing; "Configuring…" held 10 s on the bench by a header promising more than it sent, ending in a `ResyncRequest` at exactly 10.000 s; a bad CRC answered `BadCrc`; unplugging and killing the host mid-transfer each recovered with a clean fresh session.

**Framing on the Control channel: one transfer carries one or more WHOLE frames; a frame never spans two transfers** (decided 2026-09-18, bilateral — mirrored in [service §16.1](../service/16-pod-protocol.md)). USB preserves transfer boundaries end to end, and the largest frame in the catalog is 26 bytes against a 64-byte max packet, so a frame physically cannot be split. Pod therefore buffers nothing across transfers: a malformed transfer is discarded whole and the next one starts clean, which makes a persistent parser desync *structurally* impossible rather than something to recover from. This replaces the byte-stream reassembly the firmware carried while it used TinyUSB's stock vendor class, whose FIFO API erased packet boundaries and so forced frame lengths to be inferred from the message ID — along with an invented flush-and-resync recovery that no part of the protocol specified. Pod still parses each transfer as a *sequence* of frames rather than assuming exactly one: Service sends one frame per write today, but nothing in the wire format forbids coalescing and tolerating it costs a loop.

## 2.4 TinyUSB implementation notes

**Pod needs its own TinyUSB class driver — `CFG_TUD_VENDOR = 0`.** This is the one structural consequence of the four-endpoint shape, and the reason is specific: TinyUSB's stock vendor class keeps exactly **one** tx stream and **one** rx stream per instance. Given four endpoints on one interface, `vendord_open()` opens all four at hardware level, but each additional IN endpoint *overwrites* the previous one's stream (`tu_edpt_stream_open(&p_vendor->tx.stream, desc_ep)` inside its endpoint loop) — so only the last IN/OUT pair stays reachable through the `tud_vendor_n_*` API, and the other pair is open but unusable. Read from source, not assumed.

The replacement is a ~140-line class driver registered through the weak `usbd_app_driver_get_cb` hook, driving both pairs with `usbd_edpt_xfer()` directly: `src/auris_link.c`, grown from the loopback prototype (§2.1) to carry both channels. Points that matter in it:

- **This is firmware, not a Windows driver.** TinyUSB calls its internal endpoint handlers "class drivers". Windows still binds its own in-box `winusb.sys` — nothing is installed, signed or INF-described on the host. Writing an actual Windows driver would mean an INF, an EV code-signing certificate, Partner Center attestation signing and an admin install step, for no benefit WinUSB doesn't already provide. Never do it for this device.
- **The driver array must stay valid for the lifetime of the stack** — `static const`, as TinyUSB's own comment on the hook requires.
- **`open()` must return the number of descriptor bytes it consumed**, and should open every endpoint the interface declares rather than a fixed pair — that generality is the whole point.
- **Arm both OUT endpoints in `open()`**, so the host can send on either channel immediately.
- **Re-arm an OUT endpoint only after its reply has been handed off**, so a buffer is never reused while a transfer still references it.
- **Outbound frames are queued, not written straight to the endpoint** (decided 2026-09-18, a real addition over the reference implementation, which only ever echoes one packet at a time). Only one transfer can be in flight per endpoint, but the protocol legitimately produces bursts — a `ChangeStart`, several deltas and a `ChangeEnd` can all drain from the Core 1 intent ring in a single pass. `src/auris_link.c` keeps a 16-slot TX queue and kicks the next transfer from the IN endpoint's own completion callback. **On a full queue it drops the newest frame, not the oldest**: everything already queued has been accepted, and a dropped `ChangeEnd` is recovered by Service's `change-timeout-ms` ([service §16.3](../service/16-pod-protocol.md)), whereas a dropped `ChangeStart` would leave later deltas unbracketed — strictly worse. Intents never reach that drop since 2026-10-15: Core 0 takes one from the cross-core ring only while a slot is free, so a burst waits in the ring ([§3.5](03-multicore.md)); the rule still covers Core 0's own frames. A drop counter is exposed so the loss is never silent.
- **`HandshakeRequest` flushes the TX queue before the reply is queued** — a correction forced by a real hardware failure, 2026-09-18, not a precaution. The drop-when-full rule above has one case where "everything already queued has been accepted" is the wrong instinct: the `Handshake` reply is the one frame the entire session depends on, and it must not lose its place to a backlog. That backlog is easy to accumulate, because **Pod cannot tell that a host went away**. USB raises no bus reset merely because a handle was closed, so a host that dies without sending `ServiceStopping` (a crash, a kill, a debugger stop) leaves the link `ACTIVE` and Pod keeps queueing intent frames into an endpoint nobody drains. Observed exactly that: the queue filled, the next `HandshakeRequest`'s reply was dropped, and the host waited for a `Handshake` that could never arrive. Flushing is also the right semantic independently — a `HandshakeRequest` *means* a new session, so the previous session's frames are stale by definition, the same reasoning the bus-reset path already used. A transfer already in flight is left to complete rather than aborted; one stale frame is cheaper than the complication.
- **The Data channel's OUT endpoint is always armed**, one packet at a time, and re-armed after its packet has been handed to `bulk_transfer.c`, so a host write completes predictably instead of hanging against an unarmed endpoint.
- **The MS OS 2.0 descriptor is still served with the stock vendor class compiled out.** `usbd.c` routes *every* `TUSB_REQ_TYPE_VENDOR` control request to the weak `tud_vendor_control_xfer_cb` at device level, before any class driver is consulted — so overriding that hook works regardless of `CFG_TUD_VENDOR`. Verified in source; it is not obvious and is easy to assume otherwise.
- **`tud_vendor_control_xfer_cb` must be implemented at all.** TinyUSB's default weak version stalls every vendor request, including Windows' fetch of the MS OS 2.0 set, which makes the descriptor bytes dead data. Match on `bRequest == <the value the BOS descriptor advertises>` and `wIndex == 7` (`MS_OS_20_DESCRIPTOR_INDEX`).
- **`TUD_VENDOR_DESCRIPTOR()` hardcodes Bulk endpoints**, so the interface and endpoint descriptor bytes are hand-written. (The stock vendor class itself is endpoint-type-agnostic — `vendord_open()` forwards whatever descriptor it parses to `usbd_edpt_open()` — so Interrupt semantics never needed a custom driver; four endpoints did.)
- **`tusb_init()`'s no-argument form does not compile against pico-sdk 2.3.1's TinyUSB** — it static-asserts that `CFG_TUSB_RHPORT0_MODE` is defined, which pico-sdk does not define. Use `tud_init(BOARD_TUD_RHPORT)`.
- Per-Pod USB serial number comes from the boot flash chip's 64-bit unique ID (`pico_get_unique_board_id_string()`, `pico_unique_id` SDK library), hex-formatted — cached at boot, no EEPROM or manual per-unit provisioning step. RP2350 itself has no unique per-chip silicon ID; the flash chip's ID is the practical source. Well inside `PodIdentityPolicy.MaxSerialLength` (126 UTF-16 code units).
- No WebUSB BOS platform capability — Auris needs native Windows WinUSB access, not a browser, so the BOS descriptor carries exactly one platform capability (MS OS 2.0). (`bcdUSB = 0x0210` is covered in §2.1; it is a hard requirement for BOS to be requested at all.)
- **`bcdDevice` is a fixed hardware revision, `0x0001`, not the firmware version** (decided 2026-10-01, `src/usb_descriptors.c`). From firmware 0.1 to 0.4 it was wrongly derived from the firmware's Major.Minor (`0x0001`–`0x0004`), on the assumption that a moving value keeps a changed descriptor set from inheriting Windows' cached verdict. That was never demonstrated: the 2026-09-17 composite test reused already-burnt IDs without trouble, and the 2026-09-18 template reproduced both the failure and the fix under one fixed `bcdDevice`. On the PC, nothing of ours reads it (the firmware version travels in `Handshake`). Windows uses it only for the `REV_` hardware ID, which selects nothing for a driverless device bound through `USB\MS_COMP_WINUSB`, and as part of the key for its per-model `usbflags` cache. So tracking the firmware gained nothing and cost a new hardware ID, a repeated device setup and a leftover `usbflags` entry on every minor release. It went back to `0x0001`, the value the first firmware shipped with; a Pod coming from 0.4 is set up by Windows once more, for the last time. Raise it only deliberately, for a real hardware revision; when a descriptor change meets a stale verdict during bring-up, clear the cache (§2.2, "Clearing Windows' cached verdict") instead.

## 2.5 The USB stack is genuinely, not just nominally, interrupt-driven — with one necessary exception

TinyUSB already splits ISR-level work (the hardware USB IRQ, `dcd_int_handler`, wired up automatically) from process-level work (`tud_task()`, which drains what the ISR queued) — this split exists because most USB operations aren't safe to run directly inside the ISR. The gotcha: most TinyUSB example code calls `tud_task()` in a tight, unconditional `while(true)` loop, which is polling-shaped even though the underlying hardware access is IRQ-driven — the CPU never rests. Core 0's real loop ([§3.2](03-multicore.md)) should instead have the USB ISR set a flag/signal a semaphore, sleep via `__wfe()` until woken, then call `tud_task()` exactly once per wake — genuinely event-driven end to end, consistent with [root §4.1](../../CLAUDE.md). LVGL's own render tick ([§4](04-display-rendering.md)) is the one acknowledged exception to "no periodic anything," and it's a different category of thing (a render clock, not a re-query of external state) — see [§4.3](04-display-rendering.md).

## 2.6 Open, not yet decided

Retired: its points live in [§8](08-open-product-decisions.md), with every other open item of this document.

## 2.7 Link State, Availability Gating, and Injected Intent

Implemented and **hardware-confirmed 2026-09-19** against `tests/Auris.PodTestBench/`, the service-down timeout included (duplex Phase 6: a killed host read `NO SVC` 1000 ms after the next unanswered gesture, §2.9). All three are Pod-side obligations that `src/Auris.Service/CLAUDE.md` already specified; none is new design, and this section records where each is met rather than re-deriving it ([root §8](../../CLAUDE.md)). What was confirmed, and the trap the first attempt fell into, is at the end of this section.

**Link state** (`pod_state.h`) is `WAITING_HANDSHAKE` → `ACTIVE` → `REJECTED` / `SERVICE_UNAVAILABLE`. Only `ACTIVE` sends; every other state flushes the TX queue and goes quiet until a fresh `HandshakeRequest` re-arms it, which already flushes by §2.4's rule. `Unanswered` (§2.8) is **not** a member of this enum — the link is healthy there, it is the Pod's confidence in its own mirror that is not, so it is tracked separately and does not silence the Pod.

**Service-down detection** is [service §16.5](../service/16-pod-protocol.md)'s lazy fallback, and §2.4's "Pod cannot tell that a host went away" is the *problem statement* it answers — read them together. Concretely: `auris_link.c` timestamps each frame as it goes in flight, and `control_link.c` moves to `SERVICE_UNAVAILABLE` when one has been outstanding for `SERVICE_STALL_TIMEOUT_MS` (1000 ms). When no host read is pending WinUSB posts no IN token, so the transfer never completes — that non-completion is the whole signal. Core 0 is woken at least every 500 ms by the watchdog nudge ([§3.4](03-multicore.md)), so no timer of its own is needed. §16.5's accepted trade applies unchanged: an untouched Pod cannot notice at all, because no periodic Service→Pod traffic exists anywhere in this design ([root §4.1](../../CLAUDE.md)). Detection is guaranteed only at the next interaction. §16.5's *primary* mechanism, the bus events, is the next subsection.

**Leaving `SERVICE_UNAVAILABLE` by asking** (protocol 6, 2026-10-15). The verdict cannot tell a dead Service from one that only stopped reading for a while, and Service cannot see the difference either ([service §16.5](../service/16-pod-protocol.md)). The frame the verdict gave up on is the answer: `auris_link_flush_tx` keeps it in flight, so if it completes later a host is reading again. `check_reconnect_due` (armed only by the stall verdict, never by `ServiceStopping`) then sends one `ReconnectRequest`; the completion wakes Core 0, so this is event-driven. A tap on the no-service view (`POD_INTENT_RECONNECT_REQUEST`) sends one too, but only in `SERVICE_UNAVAILABLE` with `auris_link_tx_pending() == 0`: while a frame is stuck that is the automatic path's job, and an unread request of its own blocks the next tap, so no timer limits the rate. It covers what the automatic path cannot: a `ServiceStopping` that was not followed by a restart, and a transport reset that cleared the stuck frame unread. Neither path leaves the state: only Service's `HandshakeRequest` does, so the session-boundary rules below are unchanged. Verified on Virtual Pod (`FirmwareTests`) and on hardware 2026-10-15: `service-loss` passed (the request 2 ms after the stuck frame was read), two taps with a frame stuck added nothing, two taps while reads were stopped gave one request, and a tap with the host reading gave one at once.

**Bus events: suspend, resume, mount (built and hardware-confirmed 2026-10-02, firmware 0.5.0).** The Pod acts on TinyUSB's `tud_suspend_cb`, `tud_resume_cb`, `tud_mount_cb` and `tud_umount_cb`, all in `control_link.c`. What Windows does was measured first, with a Dev-build probe that counts each callback (`usb_bus_probe.h`, the developer tools' USB bus card):

| On the PC | Bus events | Service afterwards |
|---|---|---|
| Device disabled in Device Manager | suspend | transport closed |
| … re-enabled | **mount**, with no resume and no unmount | new session, `HandshakeRequest` |
| PC sleep (S3) | suspend | frozen with the rest of the PC |
| … wake | **resume**, with no new mount | **the same session; sends nothing** |

The last row decides the design. Sleep freezes Service with its WinUSB handle open, so after wake it carries on as if no time had passed and never re-handshakes. A suspend therefore means "the host is not there right now", not "the session is over", and it is kept as a **`bus_suspended` flag beside the link state**, not as a link state: folding it into `SERVICE_UNAVAILABLE`, which only a `HandshakeRequest` leaves, would strand the Pod on "No service" after every wake.

- **Suspend**: the flag is set, the Pod is not controllable and goes dark (§2.10). An open gesture is closed on the Pod's side and its residue swallowed, as on the other force-close paths, but **no `ChangeEnd` is sent**: nothing can be queued while the bus is suspended (`tud_ready()` is false). Service closes its side on `change-timeout-ms`, as for any lost `ChangeEnd`. The stall detector and the resync waits pause.
- **Resume**: the clock comes back up, the flag clears, the panel and touch wake (§2.10), the controls return on the same session with the same values, and the stall clock restarts — a frame in flight at the suspend could not complete while the PC slept, and charging that to the detector would read every wake as a dead Service.
- **A later mount** (re-enabled, or a port reset): a session boundary. The Pod returns to `WAITING_HANDSHAKE` and waits for the new session's handshake, which always follows. At boot the link is already waiting, so the first mount changes nothing.
- **Unmount**: the same boundary. Rare on a bus-powered device, which usually loses power with the host.

**Nothing is asked of Service on resume, deliberately.** Nothing on the PC runs in S3, so no volume, mute or device change can happen during the sleep; what changes at wake reaches the Pod through Service's normal events. Confirmed on hardware with a Logitech headset muted by its own switch during sleep: its driver re-read the headset after wake, Windows' mute changed, and the Pod followed through the normal `StateSync`. A `ResyncRequest` on resume would have returned the same values Windows already had (user's decision, 2026-10-02).

All three paths were confirmed on hardware 2026-10-02: disable shows "No service" at once and enable restores the controls after the handshake; sleep shows "No service" and wake restores the controls with no touch (both now go dark instead, §2.10); a volume change from Windows right after wake reaches the Pod. This closes [service §22.2](../service/22-first-real-pod-run.md) finding 5. Windows has not been seen to suspend the Pod on its own while the PC is awake (selective suspend is not requested by the descriptors); a long idle is kept under watch ([§8](08-open-product-decisions.md)).

**Availability gating.** `StateSync`'s `Paired`/`AudioAvailable` flags are carried into Pod state and published to Core 1, not discarded. Intent is emitted only when *controllable*: link `ACTIVE`, flags received, and both bits set. Three consequences worth stating, because each was a live defect before this change:

- An orphaned or audio-absent Pod emits nothing, per [service §6.2](../service/06-entity-lifecycle.md)'s `PairedAudioUnavailable` row ("must not be shown on the Pod's own screen or presented as live-controllable").
- "Not yet told" is a distinct state from "told we are orphaned". Between `Handshake` and the first `StateSync` the Pod has been told nothing, and must not default into either — previously it began emitting the moment the link came up, sending user intent before Service had said whether the Pod was even paired.
- `Paired` clear with `AudioAvailable` set is [service §6.5](../service/06-entity-lifecycle.md)'s unused combination and is treated as orphaned regardless; requiring both bits gives that for free.

`pod_state.c` deliberately has no single-field volume/mute setter. Those two fields only ever change because Service said so, which always arrives as a whole `StateSync`; a narrower setter is a way to write the mirror without confirmation, which is what [root §5.1](../root/05-interoperability.md) forbids.

**Injected intent.** `SetVolume`/`SetMute` are the debug-injection pair ([service §16.1](../service/16-pod-protocol.md)) — "act as though the user just did this on the display", never new truth. They are routed Core 0 → Core 1 over their own ring and replayed through the *same* intent path real touch will use, producing a normal bracket whose value stays provisional until a `StateSync` confirms it. Synthesizing the bracket on Core 0 would be shorter and would test nothing: it would bypass the intent ring and, once LVGL exists, leave the widget unmoved. Injection is subject to the same controllable gate as any other intent — it is not a way around it. Because brackets on Core 1 are synchronous, an injection arriving during one runs only after it closes — the same constraint a real finger has, and what keeps the outbound frame sequence well-formed.

**Pod-side echo filtering, force-close, and `ResyncRequest`** (added 2026-09-19, hardware-confirmed the same day; bilateral, so [service §16.6](../service/16-pod-protocol.md) carries the mirror and the reasoning about why suppression stops being load-bearing):

- A `StateSync` arriving while a bracket is open has **the field the gesture edits dropped**, **the other field kept** and its `Flags` **applied** (per field since 2026-10-14; before, both values were dropped). Service cannot close this window from its side — it decides to suppress on receiving `ChangeStart`, by which time a frame it dispatched a moment earlier is already on the wire — so the Pod enforces it rather than trusting it, which also covers a Service that echoes by mistake. The field split is the point: the gesture's own field would fight the finger and is superseded by the resync anyway; the other field is a real change made elsewhere (a mute from Windows during a volume drag), which Service forwards mid-bracket for this ([service §3.6](../service/03-macro-architecture.md)); the flags say whether the gesture has any live counterpart at all and must land immediately. This also removes the mid-gesture discard found in testing, where a late resync silently threw away a completed drag.
  - **The kind travels with the gesture, not on the wire.** Core 1 knows it the moment the finger lands (the arc is volume, the centre is mute) and passes it as the value of its `ChangeStart` intent, so Core 0 knows it before the bracket's first value — a sync can land in between. The wire's `ChangeStart` stays empty.
  - **The kept field is not a confirmation.** It goes into the mirror with its own sequence (`volume_seq`, `muted_seq`), not `confirm_seq`, and leaves `sync_state` alone: the gesture is still pending until the post-`ChangeEnd` resync. Core 1 takes it at once unless a finger is on that same control, in which case it waits for the release like a confirmation.
- **Availability lost mid-gesture force-closes the bracket**: Core 0 emits `ChangeEnd` itself and swallows Core 1's remaining deltas and its duplicate `ChangeEnd` until the next `ChangeStart`. Abandoning it instead would strand Service's bracket state machine until `change-timeout-ms` for a gesture already over.
- **`ResyncRequest`** (all three paths hardware-confirmed 2026-09-19 — fired-and-answered, fired-and-ignored, and cancelled by a new gesture; §2.9) is armed on `ChangeEnd` and disarmed by any inbound `StateSync` *or* by a new `ChangeStart` — a fresh gesture supersedes a pending request, since the answer would only land mid-bracket and be filtered out. The filter is the backstop for the race where the request went out microseconds before the gesture began; the two layers are deliberate. Asked once per arming, not repeatedly. (This bullet used to justify that with "an unanswered request is itself traffic that stalls, which §2.7's service-down detection already covers" — **disproven on hardware 2026-09-19**, see §2.8. What happens after an unanswered request is now a state of its own, not a gap left to the stall detector.) **The wait must exceed Service's `change-timeout-ms`** (default 1500 ms) — a lost `ChangeEnd` means Service only lifts suppression on that sliding timeout, and asking sooner would interrupt a Service that is correctly still quiet. That relationship is *not* computed anywhere and nothing enforces it (corrected 2026-09-21): the Pod holds no copy of `change-timeout-ms`, and Service does not derive this wait from it either — respecting the relationship is manual calibration, the developer's job ([§9](09-runtime-tunables.md), [service §18.2](../service/18-release-variants.md)). The Pod's own value is 2000 ms, chosen by hand with Service's 1500 ms default in mind, and it is what the Pod runs on unless an override is deliberately saved for this unit on the PC and sent — normally never.

**A `HandshakeRequest` is a session boundary, including `ACTIVE` → `ACTIVE`** (added 2026-09-19 after Phase 6 testing; the defect it fixes was found on hardware, not by reading the code). The only realistic way one arrives mid-bracket is that the previous Service died, the Pod has not noticed yet (detection is lazy, above), and a new Service has introduced itself in the gap — so the gesture in flight was already being made against something that was not there, and its deltas were going nowhere. Nothing is worth carrying across. Three things follow, and none of them held before:

- **The bracket is closed and the residue swallowed** until the next `ChangeStart`, exactly as the availability-lost path does. Previously this was the one path in `control_link.c` that broke "no delta ever appears outside a bracket": four deltas and a `ChangeEnd` from the dead session landed in the new one, whose `ChangeStart` had never been sent.
- **No `ChangeEnd` is emitted**, which is the deliberate *opposite* of the availability-lost and `Unanswered` force-closes. Those close a bracket the same Service opened and would otherwise strand its state machine; here the new Service never saw the `ChangeStart`, so an unmatched `ChangeEnd` would be the same defect as the unmatched deltas, only tidier-looking. Same reasoning, different premise, different action.
- **`flags`/`flags_known` are reset.** `pod_state_set_link` used to skip this when the new state was already `ACTIVE`, which let the Pod carry the dead session's pairing into the new one and emit intent to a Service that had told it nothing yet — the exact thing the availability gate above exists to prevent, reached through the one door that bypassed it. Every call to `pod_state_set_link` is now treated as a session boundary. The cost is about a millisecond of not-controllable before the new `StateSync` lands.

One consequence the Pod **cannot** fix, deferred to Service: a frame already handed to the endpoint hardware when the old host died cannot be recalled. `auris_link_flush_tx` keeps the in-flight transfer by design, and TinyUSB's *device* stack has no abort API (only open/close/xfer/stall — and closing the IN endpoint to force it would reset the data toggle, making the host silently drop the next packet as a retransmission, which is strictly worse than one stale frame). So a new Service can receive one orphan frame ahead of the `Handshake`. The rule that makes it harmless is Service-side and is recorded in [service §16.2](../service/16-pod-protocol.md): discard every inbound frame on a transport until that session's `Handshake` has arrived. **Implemented there 2026-09-21**, so nothing on this side is waiting on it any more.

**The state mirror is a mailbox, not a ring** (2026-09-19) — see [§3.3](03-multicore.md). Injection keeps a ring because every one of those must be delivered; the mirror does not, because only its newest value has any meaning.

**Hardware results, 2026-09-19.** Mirror adoption both fields (next bracket starts from the fed value, not the Pod's own last position); **no echo** — nothing is emitted in response to a `StateSync`, which [service §3.6](../service/03-macro-architecture.md) calls non-negotiable; the availability gate closing on `AudioAvailable` clear, staying closed on `Paired` clear, and reopening from the newly fed value; injection producing a well-formed bracket and resetting the idle cycle; and a **25-message `StateSync` burst** in which the final value wins, which is the case the old ring would have failed. Incidentally confirmed at the same time: because no `StateSync` ever confirms a bracket in this bench yet, mute never alternates and volume always restarts from the mirror — the Pod visibly discards its own last position, which is [root §5.1](../root/05-interoperability.md) working rather than being assumed.

**What an unanswered `ResyncRequest` actually leaves behind (2026-09-19).** Confirmed against a bench that received the request and deliberately did not answer it — a Service still draining the pipe, so nothing stalls and §16.5's detection never fires. The Pod asks exactly once per `ChangeEnd`, never retries, and stays fully live: brackets well-formed, link `ACTIVE`, no silence. Its mirror then stays pinned at the last confirmed value indefinitely, so every gesture is silently reverted — six in a row with zero net effect. This is correct (there is no truth available to show, and inventing one is what [root §5.1](../root/05-interoperability.md) forbids) and it has **no firmware remedy**; it is a UI obligation. Note it is *not* one of the five states that present as "the Pod stops emitting" — it is harder to notice than those, because from the host the Pod looks healthy. With the mid-gesture resync finding, that is two independent cases arguing the pending state needs a user-visible outcome ([§4.5](04-display-rendering.md)/[§8](08-open-product-decisions.md)).

**The trap the first attempt fell into, worth keeping.** The stall clock (above) originally kept running across a session boundary. `auris_link_flush_tx()` deliberately preserves the transfer already in flight, but that transfer belongs to the *previous* session and may have been stalled since the old host vanished; the first check after a new `HandshakeRequest` therefore charged the old session's silence to the new one and flushed the `Handshake` reply it had just queued. On hardware this looked like a Pod that answered a handshake with a stale `ChangeStart` and then went silent forever. It is the 2026-09-18 failure (§2.4) in new clothes — the handshake reply lost behind stale state — reached by a different route, which is the second time that specific thing has bitten. **Any new "is the host still there" signal must be reset by the flush, not merely consulted after it.** Note also that this was invisible to a clean-boot test: it needs a previous session to have died with a frame in flight.

## 2.8 The `Unanswered` State, and the Three Values Behind the Control

Decided with the user 2026-09-19 off the back of the hardware run in §2.7, implemented and hardware-confirmed the same day; the widget half (hidden controls, the status view, the resync tap) came with LVGL and touch on 2026-09-20 ([§4.5](04-display-rendering.md)).

**The problem it answers.** A Service that is alive and reading the pipe but never answers stalls nothing, so §16.5's detection cannot see it (the correction is recorded in [service §16.6](../service/16-pod-protocol.md)). Measured on hardware: six consecutive gestures, each silently reverted, the Pod looking perfectly healthy from the host throughout. It has no firmware remedy — there is no truth available to display, and inventing one is what [root §5.1](../root/05-interoperability.md) forbids — so the obligation is to **stop pretending**, visibly, rather than to guess.

### Three values, not two

The mirror was doing two jobs — "what Service last confirmed" and "what to draw" — and that conflation is what produced the observed flick: the slider snapping back to the confirmed value at the first tick after `ChangeEnd`, then jumping forward again when the resync landed.

| Value | Written by | Meaning |
|---|---|---|
| **Confirmed** | inbound `StateSync` only | Service's truth. The mirror, unchanged from today. |
| **Provisional** | `ChangeEnd` | What the user last asked for, not yet confirmed. Cleared by any `StateSync`. |
| **Displayed** | derived | What the widget shows, and **where the next gesture starts**. The finger owns it during a gesture; otherwise it is the provisional value if one is pending, else the confirmed one. |

[§5.1](05-touch-interaction.md) is intact because nothing claims the provisional value is true — it is a display and an interaction base, and any `StateSync` overrides it immediately. The rule the user set: **between `ChangeEnd` and the answer, the control stays exactly where they left it.** Grab the slider again before the answer arrives and it moves from where it graphically is, not from the last confirmed value. Invalidating the control, or showing anything is wrong, happens only *after* the Pod has given Service its chance to answer — never as the opening move.

### The state

`Unanswered` is entered when a `ResyncRequest` reaches its deadline with no reply, and is left **only** on an inbound `StateSync`. It is deliberately *not* `SERVICE_UNAVAILABLE`: that state means "stop emitting, wait for a handshake," whereas here the link demonstrably works — frames complete — and going quiet would discard the cheapest recovery available. Overloading it would also make two genuinely different situations indistinguishable, which is the failure mode this whole campaign exists to avoid.

While in it:

- **The normal controls are hidden.** Not dimmed — hidden. The Pod does not know the values any more, so there is nothing honest to draw.
- **A centred `sync_problem` icon** stands in for them (a spinner until 2026-10-13, [§4.5](04-display-rendering.md) says why it changed), with a fullscreen invisible touch target over it. Touch is independent of what is drawn: any touch anywhere fires one `ResyncRequest`.
- **No intent brackets are emitted** — a touch produces a bare `ResyncRequest`, never a `ChangeStart`/delta/`ChangeEnd`. There is nothing to edit from.
- **The second request fires on entry**, immediately. The remaining ones are touch-driven.

### Both waits are keyed on delivery, not on a worst case

The first implementation waited 2000 ms for the resync and 1500 ms for the answer, which put
"Not responding" 3.5 s after a silent gesture — seconds-long timeouts in a path that a healthy Service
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
to live in `tunables.h` is gone. Second, **the paired-setting coupling in [§9](09-runtime-tunables.md) narrows to the
queue-drop row**: on the normal path the Pod no longer needs Service's `change-timeout-ms` to be
related to its own wait at all.

### A new `ChangeEnd` must not restart an outstanding question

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

### Why the retry cadence is this and not a timer

A timed heartbeat was considered and rejected: §16.5 already accepts, as a deliberate principle, that **state is only guaranteed fresh at the moment of the next interaction** — an untouched Pod cannot notice a dead Service at all, by design. A periodic "are you there yet" for this one anomaly would contradict that everywhere else holds, to cover a case where nobody is looking at the device. Touch-driven retries are the same principle applied to recovery, and they cost no timer and no protocol.

The immediate second request has a specific job beyond being a third attempt: **the first request may never have reached the wire at all.** `send_frame` drops the *newest* frame on a full TX queue (§2.4), so a full queue silently eats the `ResyncRequest` and the Pod would enter `Unanswered` without having asked anyone anything. Firing again at once covers exactly that, since the queue has usually drained by then. Matching rule, implemented: **`check_resync_due` honours `send_frame`'s result and stays armed when the send failed**, retrying on the next poll — disarming on a dropped frame would be a silent hole in the one path whose whole job is recovering from silence.

**Hardware results, 2026-09-19.** Entry: request at `ChangeEnd` +251 ms, `UNANSWERED` +251 ms later, second request in the same millisecond, then only touch-driven requests at exactly 5 s and **no brackets at all**. Holding the user's value: with nothing ever confirmed, a later bracket resumed from 4800 — the previous gesture's endpoint plus one step — where the old firmware restarted from the confirmed 0 every time. Force-close, re-confirmed under the delivery-keyed timing: a 12-step drag opened 300 ms after an unconfirmed `ChangeEnd` was cut short after its *first* delta by a `ChangeEnd` the Pod emitted itself, at exactly +502 ms, with request #2 in the following millisecond. Core 1 went on running that drag for another 4.7 s, producing ~11 more deltas and its own `ChangeEnd` — **every one swallowed**, so the wire carried exactly one `ChangeEnd` for that bracket and no delta after it. That is a far harder test of the swallow rule than the run that produced it. (Core 1 only noticed the state change when its synchronous drag returned, so its retry taps began late; a real LVGL UI is not synchronous and would drop the controls immediately. Simulator artifact, not state machine.) Recovery: with Service answering again, the *next touch* was answered, `UNANSWERED` cleared, brackets resumed after one idle gap, and volume continued from the confirmed value with no lingering state.

The user's reasoning for entering the state on the *first* miss, recorded because it is the part most likely to be second-guessed later: a missed answer is already a compound failure — the automatic post-`ChangeEnd` resync did not arrive *and* the direct question went unanswered — and since Service sends its authoritative `StateSync` on the `change-timeout-ms` close too ([service §3.6](../service/03-macro-architecture.md)), even the lost-`ChangeEnd` path had its own chance to recover first. Waiting for a second miss would buy nothing except a longer period of showing the user a value the Pod has no reason to trust.

## 2.9 The duplex test campaign (2026-09-19)

Before it, everything confirmed was half-duplex in practice: the bench spoke only when a human typed. The campaign gave the bench a Service that produces traffic of its own (today `ServiceHelper`'s generators and resync policy, [§11](11-test-bench.md)) — an **external-change feed** (unsolicited `StateSync`, held while a bracket is open and folded into the resync, as Service does) and a **post-`ChangeEnd` resync** (matching, divergent, delayed or withheld) — and ran six phases on hardware. **All passed.** The firmware-side results are written into §2.7, §2.8, [§3.3](03-multicore.md), [§3.5](03-multicore.md) and [§4.9](04-display-rendering.md); what follows is what has no other home.

| Phase | What was proven |
|---|---|
| 1 External feed | Mirror adoption; **no echo**: ~20 unsolicited `StateSync` over 17 s drew nothing; a 25-message burst ends on the final value; the availability gate closes, stays closed, reopens |
| 2 Matching resync | The loop closes and stays closed: one resync per `ChangeEnd` at ~1 ms, none during a bracket, no drift over six brackets |
| 3 Divergent resync | The Pod always adopts Service's value and discards its own; with divergence off the loop closes on the very next bracket. A resync landing *mid-gesture* silently discards the gesture just finished — the evidence behind §2.8's design |
| 4 External change during a bracket | Held, folded into the resync, adopted in one step; no intermediate value reaches the Pod |
| 5 Sustained load | ~145 000 frames at ~170× gesture rate, bracket structure never broken; intent ring peak 1/16 ([§3.5](03-multicore.md)); backpressure lands in the TX queue; a dead host at that rate drops 135 frames ([service §16.5](../service/16-pod-protocol.md)) |
| 6 Negative and lifecycle paths | All five look-alike silent states distinguishable on the debug screen ([§4.9](04-display-rendering.md)); `HandshakeRejected` is sticky until a fresh `HandshakeRequest`; mid-session `HandshakeRequest` reply reaches the wire in ~1 ms; the orphan frame across a host *process* death reproduced ([service §16.2](../service/16-pod-protocol.md)); three mid-session-handshake defects found and fixed (§2.7) |

**The echo-filter race, measured.** At a zero gap between gestures, 54 of 917 delivered external syncs (5.9%) landed inside a Pod bracket despite the bench's own suppression; every one was caught by the Pod's per-field filter (§2.7). A residual remains even when the host models the bracket, because **the Pod opens its bracket before its `ChangeStart` reaches the host** — the same race one layer down, unmodellable from the host. This is the measured basis of [service §16.6](../service/16-pod-protocol.md)'s "suppression is not load-bearing".

**The campaign's continuity rule did not outlive its simulator.** The checker predicted every volume step as the 800 bp delta of the on-Pod interaction simulator, deleted in `4c30aeb`; real touch jumps by any whole percent and an injection carries an absolute target. Replaced 2026-10-10 by rules that hold for real input: no step size is predicted, and an injected target is matched rather than flagged (`InvariantChecker` in `tests/Auris.PodTestBench.Sdk`).

**Counters in a diagnostic must saturate, never wrap.** Every counter that feeds a *decision* is a `uint32_t` difference (wrap-immune under 49.7 days: `STL`, `tx_pending`) or compared only with `!=` (`confirm_seq`). A counter that *accumulates* and is then thresholded must saturate: a saturating counter under-reports a disaster, a wrapping one can report a disaster as perfect health.

**Harness lessons** (each produced traces that looked like a silent Pod when it was not; the first two shaped the rebuilt bench, [§11](11-test-bench.md), and [root §11](../root/11-test-tools.md)'s principles):
- **Timestamp at the point closest to the wire and flush per line.** .NET block-buffers redirected stdout, a PowerShell driver reading asynchronously stamps lines with the time its sleep ended, a piped PowerShell string prepends a BOM, and a console prompt steals the timestamp of a frame printed on its line. The bench now stamps each trace entry when it is written, flushes its JSONL per line, and is driven through its control pipe, not its console.
- **Panel-read tests: one run, one state, held open** until the reading is reported. A bench that exits drops the link, so the Pod is in a fourth state by the time anyone looks. The bench now runs until told to shut down, and takes commands from any shell while it does.
- **To test the orphan frame, the host must die and the cable stay in**: an unplug raises a bus reset and clears the very condition under test.
- **A test whose failure mode is "the device can no longer be reached" is a bad test** ([§9.4](09-runtime-tunables.md)'s sweep starving its own enumeration).
- Reaching rare timing paths takes deliberate pacing (the force-close path needed a 300 ms gap, a 12-step drag and drags only), and a bench that diverges from Service makes working firmware look broken — keep the bench's `ServiceHelper` faithful to Service's send triggers and ordering (e.g. `AudioName` before the `StateSync` that reveals the controls).

## 2.10 Low-power suspend (built 2026-10-12)

A suspended bus allows a bus-powered device ~2.5 mA. Decided by the user 2026-10-12: a real low-power state rather than declaring the device self-powered (which would be false), and **no remote wakeup** — touching the dark Pod does nothing and never wakes the PC. Built from datasheets and the board schematic; **no current has been measured** (no meter on this bench, [§8](08-open-product-decisions.md)).

**Who does what** (§3.2's split holds):
- **Core 1 goes dark** on the first snapshot with `bus_suspended` (`core1/core1_main.c`, `stay_dark`). Touch first: the read interrupt is disabled, a read in flight finishes, a finger that was down is queued as a release (so LVGL ends its gesture on the first read after the wake; Core 0 has already abandoned the bracket, §2.7), and the FT6146 goes into hibernate (G_PMODE 0x03, left only through a reset). Then the panel delivery drains and the bus is Core 1's again, as during bring-up: display off, sleep in, ~120 ms for the booster to stop, deep standby (`co5300_power_off`). LVGL is not ticked.
- **Core 1 then parks**: it tells Core 0 it is dark and sleeps in `__wfe()`, owing the watchdog no beats (`pod_watchdog_core1_parked`): waking on a timer only to beat would be polling ([root §4.1](../../CLAUDE.md)). Every state publish raises an event (`ipc/state_mailbox.c`), so the resume reaches it.
- **Core 0 lowers the clock** once Core 1 is dark (`pod_power.c`): clk_sys and clk_peri onto the USB PLL at 48 MHz, the system PLL off, then the core voltage to 1.10 V (the chip's default). clk_ref (the crystal) is untouched, so the timer and the watchdog keep their rate; clk_usb is untouched, so USB keeps working. The clock comes down only after the panel and touch sequences, which run on bus clocks derived from clk_sys.
- **On resume** (or a mount, which ends a suspend after a re-enable), Core 0 restores the voltage, waits for it, then the 220 MHz clock and clk_peri — the boot's order — **before** publishing the cleared flag. Core 1 then wakes the panel (reset, which also leaves deep standby, and the full init, ~440 ms), clears GRAM to black, restores the brightness, resets touch out of hibernate (~110 ms), counts the wake as activity and invalidates the screen.

**What stays drawing, from the schematic**: the red power LED on VSYS through 18 kΩ (~0.2 mA), the ETA6098 charger and the MP1605 3.3 V buck (quiescent currents not checked), the IMU and RTC on 3.3 V (out of scope, never configured), the flash in standby, and the RP2350 itself at 48 MHz — the largest unknown. Datasheet figures: the CO5300 draws ~135 µA in sleep in, ~3 µA in deep standby. `OLED_PWR` (GPIO 19) is left on: the schematic does not say what it switches and the vendor never turns it off, so cutting it could back-power the panel through the bus pins.

**Not tried, each a candidate once a meter exists**: clk_sys from the 12 MHz crystal (the USB controller's register side runs on clk_sys), a lower core voltage than 1.10 V, gating idle peripheral clocks while both cores sleep (`SLEEP_EN`), and `OLED_PWR`.

**Confirmed on hardware 2026-10-12** (Dev-Release, the bench as host, §11): a PC sleep took the Pod dark within a second; touches while dark sent nothing and did not wake the PC; on wake it lit up in about half a second on the same session — no handshake, no re-enumeration, so no watchdog reset at the low clock — and a mute tap and a volume drag went through. One cycle; longer use is kept under watch ([§8](08-open-product-decisions.md)).