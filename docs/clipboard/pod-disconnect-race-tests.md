# Pod disconnect mid-operation — tests needed

Flagged by the user (2026-09-13) during the Pod management implementation
session, deliberately left untested at the time — see
src/Auris.Service/CLAUDE.md §15.6 ("Also still to do").

Existing disconnect tests (`PodLifecycleTests`, `PodSessionTests`,
`DebugBridgeFlowTests`, `UsbPodDiscoveryTests`) only cover a Pod that is
either idle/orphaned or fully paired-and-settled between gestures. None of
them disconnect a Pod *while something is in flight*:

- [ ] **Mid-handshake**: transport drops after `HandshakeRequest` is sent but
      before a `Handshake` reply arrives — including right as the
      handshake-timeout timer would otherwise fire (race the two).
- [ ] **Mid-change-bracket**: `ChangeStart` received (echo suppression
      active, change-timeout timer armed), then the transport drops before
      `ChangeEnd` — confirm the pair's suppression state and timer are torn
      down cleanly, no dangling timer callback, no stuck `IsChangeInProgress`.
- [ ] **Racing an in-flight send**: transport drops while a `StateSync` or
      `AudioName` write is queued/in progress (debug bridge is easiest to
      force this on: hold the pipe write, or size a message to straddle the
      disconnect).
- [ ] **WinUSB-specific** (needs real hardware or a lower-level fake, not the
      `IUsbPodDeviceOpener`/`IUsbDeviceInterfaceMonitor` seams used today): an
      overlapped read/write completing *after* `CancelIoEx` during
      `WinUsbPodTransport.DisposeAsync` — the current drain/timeout logic is
      unexercised by any test.

Where this would live: likely `tests/Auris.Service.Tests/Pods/` (PodLink-level,
transport-agnostic via the simulated transport) plus a
`DebugBridgeFlowTests` case for the real-byte-path version of the
change-bracket race.
