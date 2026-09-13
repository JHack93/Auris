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
