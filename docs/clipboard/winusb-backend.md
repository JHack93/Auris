# WinUSB Pod backend

Real hardware transport + discovery — currently a no-op placeholder
(`UsbPodDiscovery` logs a warning and detects nothing).

See: src/Auris.Service/CLAUDE.md §3.2 (USB Watcher), §9 (IPodTransport /
IPodDiscoverySource boundary), §15.6 (backlog table).

- [ ] `WinUsbPodTransport` implementing `IPodTransport` (open/read/write/close)
- [ ] Real `UsbPodDiscovery` using `CM_Register_Notification` for arrival/removal
- [ ] Open the WinUSB handle on arrival, bind to thread pool via
      `ThreadPoolBoundHandle` (must be true overlapped I/O, not `Task.Run`
      around a blocking call — §4.2)
- [ ] Verify WinUSB device access actually works under the virtual service
      account `NT SERVICE\AurisService` (§10.7) — expected to work (WebUSB
      precedent) but unverified
- [ ] Read the serial from the USB descriptor at discovery time, before
      opening the device for I/O or sending any handshake — per the
      debug-bridge-virtual-pod.md correction, `Handshake` no longer carries
      `Serial` (§16.2), so `UsbPodDiscovery` reading it from the descriptor
      is now the *only* place real hardware's serial comes from. Needs the
      concrete descriptor/string-descriptor read mechanism (likely via
      Configuration Manager APIs, same family as `CM_Register_Notification`)
      confirmed during this work.
- [ ] Also read `VendorId`/`ProductId` at discovery time and validate them
      the same way `DebugPipePodDiscovery` validates its pipe preamble (§9)
      — shared check, not duplicated logic, even though OS-level
      interface-GUID scoping (root §2) already filters most non-Auris
      devices out before this ever runs.
- [ ] **Choose the actual `VendorId`/`ProductId` values.** Not decided yet —
      options are buying a registered USB VID (expensive), a shared
      open-source allocation (e.g. the pid.codes project), or reusing the
      RP2350/Raspberry Pi Foundation's own VID with a distinct PID (common
      for Pico-based hobbyist devices, needs checking their terms). A
      hardware-identity decision, not a protocol one — doesn't block any of
      the debug-bridge work, which only needs *some* placeholder pair.
