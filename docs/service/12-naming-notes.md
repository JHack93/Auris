# 12. Naming Notes

Internal names avoid clashing with the official component name **Auris Pod** ([root §4.6](../../CLAUDE.md)) and with common BCL/third-party type names. All confirmed:

- `PodLink` — per-device live session; `AudioLink` — per-endpoint live session.
- `AurisPair` — the Pod/Audio relationship; explicitly **not** `Pair` (too many `Pair` types in .NET and libraries).
- `UI Pipe Session` (not "Connection Session"), `UI Pipe Registry` (not "Connections Registry").
- `Virtual Pod` — the debug-bridge companion tool under `tools/debug/`; explicitly **not** "Fake Pod".
- `Orchestrator`, `Device Registry`, `Pairing Manager`, `Association Arbiter`, `Command Router`, `Event Publisher`, `USB Watcher`, `Audio Watcher`, `Persistence Manager`, `Settings Manager`, `Pipe Listener`, `Command Parser`, `IPodTransport`/`WinUsbPodTransport`/`DebugPipePodTransport`, `IPodDiscoverySource`/`UsbPodDiscovery`/`DebugPipePodDiscovery`, `Firmware Update Manager`.
- "Audio Bundle", not "Audio Group" ([§3.13](03-macro-architecture.md)) — avoids the Windows security-group sense of "group".

Windows service registration: service name **`AurisService`** (no spaces — it is also the virtual account name, [§10.7](10-security.md)), display name **"Auris Service"**.

`ChangeStart`/`ChangeEnd` ([§3.6](03-macro-architecture.md), [§16.3](16-pod-protocol.md)) — wire names chosen because they are neutral to the interaction shape (a drag or a tap) and to *why* Service wants them (echo suppression is Service's business, not the Pod's). Formerly `GestureStart`/`GestureEnd`.
