# WinUSB Pod backend

Real hardware transport + discovery. **Implemented (2026-09-13), not yet
verified against a physical Pod** — no firmware exists to test with.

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
- [ ] End-to-end against a real Pod: arrival, descriptor read, handshake,
      traffic, unplug, replug, Service restart with the Pod already plugged
- [ ] Interrupt IN behavior with short packets and `ALLOW_PARTIAL_READS`
      defaults; whether `AUTO_CLEAR_STALL` is wanted on the IN pipe
- [ ] Error codes actually returned on surprise removal (mapped today to
      "closed": `ERROR_DEVICE_NOT_CONNECTED`, `ERROR_NO_SUCH_DEVICE`,
      `ERROR_BAD_COMMAND`, `ERROR_GEN_FAILURE`, `ERROR_FILE_NOT_FOUND`,
      `ERROR_INVALID_HANDLE`, `ERROR_OPERATION_ABORTED`)
- [ ] Verify WinUSB device access works under the virtual service account
      `NT SERVICE\AurisService` (§10.7) — expected (WebUSB precedent), unverified
- [ ] Known gap: no `CM_NOTIFY_FILTER_TYPE_DEVICEHANDLE` registration, so a
      "disable device" in Device Manager (query-remove) is not honored by
      closing the handle first — it may ask for a reboot. Unplug is fine.

Decisions still needed:
- [ ] **Choose the actual `VendorId`/`ProductId` values.** Placeholder today:
      `0x1209:0x0001`, the pid.codes Test PID
      (`Contracts/Protocol/PodIdentity.cs`). Options: buying a registered USB
      VID (expensive), a shared open-source allocation (pid.codes), or
      reusing the Raspberry Pi VID with a distinct PID (check their terms).
- [ ] **The MS OS 2.0 `DeviceInterfaceGUIDs` value** Auris Pod will publish —
      discovery registers for exactly that GUID. Placeholder today: a random
      GUID in the same file. Belongs with the Pod's descriptor design
      (root §9, src/Auris.Pod/CLAUDE.md).

**Resolved (2026-09-17): Pod's descriptor is now composite, two interfaces
(`src/Auris.Pod/CLAUDE.md` §2) — confirmed this needs no change on this
side.** Only the Control interface (`MI_00`) publishes a
`DeviceInterfaceGUIDs` registry property; Data (`MI_01`) gets a bare
`WINUSB` grant with no GUID of its own. So `CM_Get_Device_Interface_List`/
`CM_Register_Notification` registered against `PodIdentityPolicy.
DeviceInterfaceGuid` naturally only ever sees Control — `UsbPodDiscovery`
and `WinUsbPodTransport` above don't need to know Pod is composite at all,
by construction, not by added filtering logic.
