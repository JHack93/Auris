# 22. First Run Against a Real Pod (2026-09-22)

Auris Service's own WinUSB backend ([§3.2](03-macro-architecture.md)) driven for the first time against a physical Pod (serial `716F4DA814D79F65`, firmware 0.1.0) — until then only `tests/Auris.PodTestBench/` had proven the path. Debug build, real Core Audio, paired with the Headset G635 capture endpoint, observed through a JSON pipe session with `trace --all --level frames` and the Pod's screen. **Every scenario passed**; it is the reference for what normal behaviour and timing look like.

## 22.1 Results

| Scenario | Observed |
|---|---|
| Arrival | Descriptor read, identity check, `HandshakeRequest` → `Handshake` → `orphaned` in ~14 ms |
| Pair | `operational`, forced `StateSync`; `AudioName` on screen |
| Service → Pod | `set-volume`/`set-mute` → endpoint → `StateSync` in ~8 ms. A Windows-mixer drag 40→70 arrived as 30 one-percent ticks, each relayed within ~5 ms |
| Pod → Service | A 42-tick drag in one bracket, every Core Audio echo held; forced `StateSync` within 1 ms of `ChangeEnd` (the Pod never needed `ResyncRequest`). Mute taps: single-toggle brackets, late echo skipped as identical |
| Injection | `inject-volume`/`inject-mute` came back ~10 ms later as well-formed Pod brackets and actuated the endpoint |
| Unplug / replug | Departure <1 ms, pair `suspended` with association kept; replug → `operational` + forced `StateSync` ~9 ms after arrival |
| Service killed | Pod kept showing connected (expected, [§16.5](16-pod-protocol.md)); first touch → "no service" after ~1 s |
| Restart, Pod already plugged | Bootstrap matched the endpoint by `HardwareSerial`, pair operational, no `warning` |
| Graceful stop | `service-stopping` on the pipe; the Pod showed "no service" at once, untouched |
| Device Manager Disable/Enable | Query-remove path: handle released, Pod `disconnected`, no veto or restart prompt, nothing in the System log; Enable → operational |
| Unplug mid-drag | Open bracket closed as `discarded — the Pod went away mid-gesture`, no residue after replug; the in-flight read ended as closed (no `IOException`, no hang) |

An unplanned burst: the G635's mute flipped 12 times in ~80 ms (its worn boom switch bouncing). Every flip was relayed and the Pod ended correct; no Service-side debouncing is wanted (the Pod's mirror is a newest-value mailbox).

Interrupt IN worked on WinUSB's default pipe policies (`ALLOW_PARTIAL_READS` defaults) for every frame size, a 42-tick drag and a 12-frame burst included; no stall was ever seen, so `AUTO_CLEAR_STALL` stays unset until one is.

## 22.2 Findings (all fixed)

1. `AudioName` was never traced → atomic `audio-name` trace event (2026-09-25).
2. Injected brackets were indistinguishable from a real finger in a trace → a command note ahead of them ([§20.1](20-trace-stream.md), 2026-09-30).
3. `pod-changed` pushed twice on some transitions → `EventPublisher.PodChanged` skips a snapshot equal to the last pushed for that Pod (2026-09-30); `pod-changed` now means the snapshot changed.
4. The Win32 code behind a "closed" transport was not logged → a read ending as closed logs `transport closed on read: {error} ({code})` at Information. Seen since: a surprise removal is `ERROR_GEN_FAILURE` (31) or `ERROR_NO_SUCH_DEVICE` (433) — no fixed code, which is why `IsClosed` keeps the whole set (`ERROR_DEVICE_NOT_CONNECTED`, `ERROR_NO_SUCH_DEVICE`, `ERROR_BAD_COMMAND`, `ERROR_GEN_FAILURE`, `ERROR_FILE_NOT_FOUND`, `ERROR_INVALID_HANDLE`, `ERROR_OPERATION_ABORTED`); a Device Manager Disable is `ERROR_OPERATION_ABORTED` (995).
5. The Pod kept showing operational while disabled → the Pod now handles bus suspend (firmware 0.5.0, [pod §2.7](../pod/02-usb-transport.md)).

What this run could not reach: the vetoed query-remove branch, left unprovoked for the reason in [§3.2](03-macro-architecture.md), and the multi-Pod shutdown hints, measured later ([§8](08-shutdown.md)).

## 22.3 Retired

Held "Still not verified" until 2026-10-04; its remaining items moved to [§14](14-open-items.md). The number is not reused.

## 22.4 WinUSB P/Invoke traps (2026-09-18)

Found by running `tests/Auris.PodTestBench/` against real hardware; both compiled cleanly and neither is catchable without a device:

1. **`CreateFile` must pass `FILE_FLAG_OVERLAPPED`.** `WinUsb_Initialize` rejects a synchronous handle with `ERROR_INVALID_HANDLE` (6), which reads like broken handle plumbing, not a missing flag. Blocking `WinUsb_ReadPipe`/`WritePipe` stay legal on such a handle with a null `Overlapped`. Service's `WinUsbPodDeviceOpener` always had the flag.
2. **`LengthTransferred` may be null only when `Overlapped` is not.** Null for both returns no error — `winusb.dll` dereferences it and kills the process with an access violation (`0xC0000005`) inside the P/Invoke, with no managed exception.

Also from the bench: pipe selection must be **by endpoint type**, never "the last IN/OUT seen" — against the four-endpoint interface that silently picked the Bulk pair. Service always filtered on `UsbPipeType.Interrupt`.
