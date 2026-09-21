# Pod disconnect mid-operation — tests needed

Flagged by the user (2026-09-13) during the Pod management implementation
session, deliberately left untested at the time — see
src/Auris.Service/CLAUDE.md §15.6 ("Also still to do").

Existing disconnect tests (`PodLifecycleTests`, `PodSessionTests`,
`DebugBridgeFlowTests`, `UsbPodDiscoveryTests`) only cover a Pod that is
either idle/orphaned or fully paired-and-settled between gestures. None of
them disconnect a Pod *while something is in flight*:

- [x] **Mid-handshake**: transport drops after `HandshakeRequest` is sent but
      before a `Handshake` reply arrives — including right as the
      handshake-timeout timer would otherwise fire (race the two).
- [x] **Mid-change-bracket**: `ChangeStart` received (echo suppression
      active, change-timeout timer armed), then the transport drops before
      `ChangeEnd` — confirm the pair's suppression state and timer are torn
      down cleanly, no dangling timer callback, no stuck `IsChangeInProgress`.
- [x] **Racing an in-flight send**: transport drops while a `StateSync` or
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

**2026-09-21 — the first three are done**, in
`tests/Auris.Service.Tests/Pods/PodDisconnectRaceTests.cs`, over the simulated
transport rather than the debug bridge: the simulated transport already goes
through `ControlFrame` encode/decode, and `FakeTimeProvider` makes the
handshake-timer race deterministic, which the bridge's real pipe would not.
No product defect found (the only failures on the way were the tests' own mistakes). The send race is repeated 20
times in one test, since any single run can land on either side of the
window. The WinUSB item stays open for the hardware run.

**2026-09-22 — hardware run done, WinUSB item still open, but narrower.** A
cable pull in the middle of a 21-tick drag against the real Pod
(src/Auris.Service/CLAUDE.md §22.1): the read in flight ended as "closed",
teardown neither hung nor threw, the open bracket closed as `discarded`, and
the replug resynced cleanly. That shows disposal under live traffic is sound;
it does not show that the specific ordering — a transfer completing *after*
`CancelIoEx` — actually occurred, and nothing we have can force it.
