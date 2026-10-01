# WinUSB Pod backend

Real hardware transport + discovery. **Implemented (2026-09-13), verified
end to end against a physical Pod on 2026-09-22** — full results and
findings in src/Auris.Service/CLAUDE.md §22. What stays open below is only
what that run could not reach.

See: src/Auris.Service/CLAUDE.md §3.2 (USB Watcher), §9 (IPodTransport /
IPodDiscoverySource boundary), §15.1/§15.2 (where it lives, how it is wired),
§15.3 (placeholders).

Done:
- [x] `WinUsbPodTransport` implementing `IPodTransport` — overlapped
      `WinUsb_ReadPipe`/`WinUsb_WritePipe` bound via `ThreadPoolBoundHandle`
      (true async, §4.2); one packet per read; per-transfer cancellation with
      `CancelIoEx`; disposal cancels, drains, then frees
- [x] `UsbPodDiscovery` using `CM_Register_Notification` (live) +
      `CM_Get_Device_Interface_List` (bootstrap), registration before
      enumeration, serialized queue keyed by interface path
- [x] Serial, VID and PID read from the device + string descriptors via
      WinUSB at discovery, before any control-channel I/O; validated with the
      same `PodIdentityPolicy` the debug bridge uses
- [x] Control pipes discovered as the interface's first Interrupt IN/OUT pair
      (Bulk data channel ignored in v1)
- [x] Tests: descriptor parsing and pipe selection; discovery logic in the full
      composition with fake native seams (enumeration + live merge,
      non-Auris devices invisible, removal/replug, open failures, handshake
      timeout from deployment config); CM registration/enumeration smoke tests

To verify at hardware bring-up:
- [x] End-to-end against a real Pod: arrival, descriptor read, handshake,
      traffic, unplug, replug, Service restart with the Pod already plugged
      — **all passed 2026-09-22** (Service §22.1)
- [x] Interrupt IN behavior with short packets and `ALLOW_PARTIAL_READS`
      defaults — every frame size in the catalog round-tripped on the
      defaults, including a 42-tick drag and a 12-frame burst. No stall
      was ever seen, so `AUTO_CLEAR_STALL` stays unset until one is
- [~] Error codes actually returned on surprise removal (mapped today to
      "closed": `ERROR_DEVICE_NOT_CONNECTED`, `ERROR_NO_SUCH_DEVICE`,
      `ERROR_BAD_COMMAND`, `ERROR_GEN_FAILURE`, `ERROR_FILE_NOT_FOUND`,
      `ERROR_INVALID_HANDLE`, `ERROR_OPERATION_ABORTED`) — **half-verified
      2026-09-22**: three unplugs (one mid-drag) and a Disable all ended as
      "closed", never as an `IOException`, so the code is in the set. Which
      one is still unknown, but no longer unknowable: since 2026-09-30 a
      read that ends as closed logs `transport closed on read: <code>` at
      Information (Service §22.2 finding 4). **Answered 2026-10-01**: a real
      unplug on installed 0.4.0-beta.1 logged `ERROR_GEN_FAILURE` (31); a
      second one the same day logged `ERROR_NO_SUCH_DEVICE` (433) — not one
      fixed code, both in the set (Service §22.2 finding 4).
- [x] Verify WinUSB device access works under the virtual service account
      `NT SERVICE\AurisService` (§10.7) — **verified 2026-09-22** by Auris
      Setup's first install (Service §14, `src/Auris.Setup/CLAUDE.md` §11)
- [x] ~~Known gap: no `CM_NOTIFY_FILTER_TYPE_DEVICEHANDLE` registration~~ —
      **built 2026-09-21** (`DeviceHandleNotification`, Service §3.2). Each
      opened Pod now gets a second registration on its own handle;
      query-remove is answered by cancelling I/O and closing both handles
      inside the callback, and a vetoed removal reopens the device because
      no arrival would otherwise ever be reported. Logic is tested through
      the `IUsbPodDeviceHandle` seam — **the native half is not**, so it
      joins the list below rather than leaving it.
- [x] Verify the query-remove path on hardware: "Disable device" in Device
      Manager should close the handle and disable cleanly with no reboot
      prompt, "Enable" should bring the Pod back, and the Pod should be
      reported disconnected in between — **passed 2026-09-22**, nothing in
      the System log. (The Pod's own screen kept showing operational while
      disabled: it cannot see a driver unload until `tud_suspend_cb` exists,
      Service §22.2 finding 5.)
- [ ] The vetoed query-remove case — still unprovoked; that branch is the
      one with no natural trigger and the worst failure mode (a Pod that
      stays dead until it is physically replugged).

**Resolved (2026-09-17): real `VendorId`/`ProductId`/`DeviceInterfaceGuid`
chosen** (`Contracts/Protocol/PodIdentity.cs`), user delegated the exact
choice ("invent VID and PID based [on what's] available for the community
and feel free"): `VendorId = 0x1209` (pid.codes shared, no-cost VID for
open/hobbyist hardware), `ProductId = 0x4155` (chosen freely under it — spells 'A'/'U' in ASCII —
confirmed unassigned against pid.codes' public registry at the time of
choosing; not yet formally reserved via a PR to pid.codes, which their own
process only requires before public distribution, not for private/dev use).
`DeviceInterfaceGuid = c8ddaaa3-a0c3-4218-ba77-56904f1daaf7`, freshly
generated, matching Auris Pod's MS OS 2.0 descriptor (`src/Auris.Pod/CLAUDE.md`
§2.2).

**Superseded (2026-09-18): Pod is no longer composite.** The 2026-09-17 note
here said Pod's descriptor was composite with two interfaces, and that only
Control (`MI_00`) published a `DeviceInterfaceGUIDs` property so Data (`MI_01`)
was invisible to discovery by construction. **Pod's final shape is a single
non-composite interface carrying four endpoints** — Interrupt pair (Control) plus
Bulk pair (Data) — presenting as one device node
(`src/Auris.Pod/CLAUDE.md` §2, hardware-confirmed).

**Discovery: still no change on this side.** The one interface publishes
`DeviceInterfaceGUIDs`, so `CM_Get_Device_Interface_List` /
`CM_Register_Notification` against `PodIdentityPolicy.DeviceInterfaceGuid`
returns exactly one path per Pod, as before. Multi-Pod is unaffected —
`winusb.sys` binds per device instance, so N Pods give N paths under the shared
GUID, distinguished by serial.

**Pipe selection: one real consequence.** Data is no longer a separate interface
hidden behind its own missing GUID — it is *on the same handle*, because WinUSB
exposes every endpoint of an interface as a pipe. `WinUsb_QueryPipe` will now
report **four** pipes, not two. The existing rule ("the interface's first
Interrupt IN/OUT pair") still selects Control correctly and still ignores Bulk,
so this is not a behaviour change — but it must now be an explicit *selection by
endpoint type*, not an assumption that only two pipes exist.

**Was affected: `tests/Auris.PodTestBench/` — fixed 2026-09-18.** Its
`PodDevice.cs` `WinUsb_QueryPipe` loop kept the last IN and last OUT endpoint and
never checked pipe type, so against the four-endpoint interface it would silently
pick the **Bulk** pair instead of Interrupt — wrong channel, no error, and it
still compiled cleanly. It now selects by endpoint type and prints all four pipes
at startup; its README was rewritten. Auris Service was never affected: its own
pipe selection (`Discovery/Usb/UsbDescriptors.cs`) already skips anything that
isn't `UsbPipeType.Interrupt`.

## Two WinUSB P/Invoke traps, both hit for real (2026-09-18)

Found by running `tests/Auris.PodTestBench/` against real hardware for the first
time. Both had compiled cleanly for as long as the bench existed — neither is
catchable without an actual device.

1. **`CreateFile` must pass `FILE_FLAG_OVERLAPPED`.** WinUSB uses overlapped I/O
   internally, and `WinUsb_Initialize` rejects a synchronous handle with
   `ERROR_INVALID_HANDLE` (6) — which reads like broken handle plumbing in the
   caller, not a missing flag, and sends you looking in the wrong place. Blocking
   `WinUsb_ReadPipe`/`WritePipe` calls stay legal on such a handle: a null
   `Overlapped` makes WinUSB allocate and wait on its own, per call, so different
   pipes remain independent. `WinUsbPodDeviceOpener` in Auris Service already had
   the flag; the bench did not.
2. **`LengthTransferred` may only be null when `Overlapped` is not.** Passing
   null for *both* does not return an error — `winusb.dll` dereferences it anyway
   and takes the process down with an access violation (`0xC0000005`) from inside
   the P/Invoke, with no managed exception to catch.

**Upside for the future**: when the Data channel is implemented, Service reaches
it through the same handle by pipe id, with no second device to discover, open or
correlate. Confirmed working end to end (both channels round-trip) in
`single-interface-dual-channel/` of `JHack93/rp2350-winusb-composite`, which also
ships `tools/PipeProbe` for inspecting the live pipe list. Device access works
unelevated, which is the relevant precedent for the virtual service account
question still open above.
