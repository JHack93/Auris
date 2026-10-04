# Pod Test Bench

A console that presents itself to a real Auris Pod (over WinUSB) the way Auris Service would, without the service. It is the mirror image of `tools/debug/Auris.VirtualPod`: that one simulates a Pod for Service, this one simulates Service for a real Pod. It is standalone and depends only on `Auris.Contracts` (the generated protocol types and `PodIdentityPolicy`) and on WinUSB via CsWin32, not on `Auris.Service`.

It lives under `tests/` rather than `tools/debug/`, which is reserved for throwaway bricks that are deleted once a result is captured. This is a permanent, reusable example.

It validates the firmware (`src/Auris.Pod/`) end to end on real hardware: enumeration as a **single non-composite node with four endpoints** ([pod §2.1](../../docs/pod/02-usb-transport.md)/[§2.3](../../docs/pod/02-usb-transport.md)), the handshake, and the Pod's duplex behaviour: bracketed intent from a real finger, `StateSync` handling, resync, and service-loss handling.

```
dotnet run --project tests/Auris.PodTestBench
```

On start it finds the Pod through `PodIdentityPolicy.DeviceInterfaceGuid`, opens it, **lists the pipes**, and immediately sends `HandshakeRequest` (Service always initiates, [service §16.2](../../docs/service/16-pod-protocol.md)). It then prints every incoming Pod→Service frame with a timestamp, including the brackets produced by touch.

The Pod exposes four pipes on one WinUSB handle. The bench picks the **Interrupt** (Control) pair **by endpoint type**, not by position. Taking "the last IN / last OUT seen" would silently choose the Bulk pair, the wrong channel, with no error. The Bulk pair (Data channel) is enumerated but has no application logic yet, and the bench does not use it. A pipe count other than four points straight at the descriptor set, before protocol traffic muddies the picture.

A typical session (the firmware version shown is illustrative):

```
Opened Pod: VID 0x1209, PID 0x4155, serial 716F4DA814D79F65
Pipes (4):
  0x01  OUT  Interrupt  max 64  interval 1
  0x81  IN   Interrupt  max 64  interval 1
  0x02  OUT  Bulk       max 64  interval 0
  0x82  IN   Bulk       max 64  interval 0
Control channel: OUT 0x01, IN 0x81
Sending HandshakeRequest (Service always initiates, docs/service/16-pod-protocol.md §16.2)...
  <- Handshake: ProtocolVersion=2, FirmwareVersion=0.4.0
> pod-name Desk Pod
> audio-name capture Desk mic
> state-sync 3000 off paired audio-available
  <- ChangeStart
  <- VolumeChanged: Volume=3100
  <- ChangeEnd
> exit
```

Drag the arc or tap the mute button on the Pod to see the brackets arrive. `help` lists everything.

## Commands

**Service → Pod**: `handshake-request`, `handshake-reject <version>`, `set-volume`, `set-mute` (the debug-injection pair), `state-sync <0-10000> <on|off> [paired] [audio-available]`, `audio-name <render|capture> <alias>`, `pod-name [name]` and `service-stopping`.

`state-sync`, `audio-name` and `pod-name` do not send a raw frame. They go through the built-in Service simulator, which owns those values. Otherwise a hand-typed value would silently revert at the next resync or handshake and make a working firmware look broken. The simulator also sends `PodName` and `AudioName` **before** the `StateSync` that reveals the controls, on the same triggers as `AurisPair` ([service §16.4](../../docs/service/16-pod-protocol.md), [§16.7](../../docs/service/16-pod-protocol.md)): `Paired` rising (so after every handshake), `AudioAvailable` rising while paired, and a rename. That order is what lets the Pod know what it is driving, and so draw the right icon and name, at the moment the controls appear.

**Service behaviour generators** (for the duplex and load tests, [pod §2.9](../../docs/pod/02-usb-transport.md)): `resync`, `answer-resync`, `resync-delay`, `diverge`, `mid-bracket-probe` and `external` (an unsolicited `StateSync` feed that stays quiet during brackets).

**Firmware update** ([pod §10](../../docs/pod/10-firmware-update.md)): `enter-loader` sends `EnterLoader`. The Pod shows its updating screen, answers `EnterLoaderAck` and reboots into the boot ROM's loader, where the bench loses it; picotool then reads, writes and reboots it. Starting the bench with `--reject-handshake` answers every handshake with `HandshakeRejected` instead of the post-handshake state. A Pod on a trial boot then never sees a `StateSync` and never confirms its image, which is how its fallback to the other slot is tested.

**Invariant checking**: `stats`, `invariants <on|off>` and `invariants reset`. Structural rules are always on, and violations print as they happen. Known gap: the value-continuity rule still expects 800-unit steps from an interaction simulator the firmware no longer has, and an injected change carries an absolute target, so it reports false violations. Switch it off with `invariants off`.
