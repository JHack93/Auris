# 11. The Pod Test Bench

An SDK for testing and debugging a real Auris Pod without Auris Service, with a front end and a scenario suite on top. It is not an emulator of Service: it sends what it is told to, at the layer it is told to — raw transfers, typed frames, or a Service-like session from opt-in helpers — and records everything. It depends on `Auris.Contracts` only, never on `Auris.Service`, so it can check Service's assumptions about the Pod instead of sharing them. The rules it follows are the shared test-tool principles ([root §11](../root/11-test-tools.md)). Rebuilt 2026-10-10/11 from the console bench of the duplex campaign (§2.9). The quick start and every command are in `tests/Auris.PodTestBench/README.md`; this chapter holds the design and what the bench established.

## 11.1 Layout

| Project | Contents |
|---|---|
| `tests/Auris.PodTestBench.Sdk` | `PodBench`, the runtime: one transport, every frame recorded, one trace and one `state` document that modules add sections to. Below it, `Transport/` (WinUSB to a real Pod, the debug pipe hosted for a Virtual Pod). Beside it: `Protocol/` (the message catalog, by reflection over the generated structs), `Session/` (what the wire says about the session), `Checks/` (the invariant checker), `Shaping/` (drop, delay, duplicate, hold outgoing frames), `Observation/` (conditions and frame matches), `Service/` (`ServiceHelper`: opt-in Service-like policies and generators), `Devices/` (every Pod by serial through `Running`, `Disabled`, `InLoader`, `Absent`; the followed Pod reopened whenever it runs), `Loader/` (picotool, by serial) |
| `tests/Auris.PodTestBench` | The front end: console, control pipe `\\.\pipe\Auris.PodTestBench.<name>`, `ctl`. Service-like by default; `--raw` turns every policy off. No logic of its own |
| `tests/Auris.PodTestBench.Suite` | The scenarios (§11.3) |
| `tests/Auris.PodTestBench.Tests` | The SDK against fakes and a fake clock, and the stack and the suite against an in-process Virtual Pod over a real pipe |

**The loader goes through picotool, not a PICOBOOT client of the bench's own**: an implementation independent of Service's writer ([service §23](../service/23-pod-firmware-update.md)) checks it rather than repeating it. The cost: it cannot cut a write at a chosen sector.

**`expect` starts where the last sending command began**, not after the last frame sent: a policy's own answer can overtake that point (found live). Every number in a state document is an int, so readers can use `GetValue<int>()`.

## 11.2 Running it on hardware

WinUSB gives the Pod to one process at a time, so the installed Service is stopped for a bench run and started again after; `AurisService` stops and starts without elevation (`Stop-Service`, `Start-Service`). Drive the bench through `ctl`, never through its console's output: every trace entry is stamped when it is written and flushed to `trace.jsonl` per line, which is what retired the duplex campaign's timing traps (§2.9). Before loading a `.uf2`, check its version with `picotool info -a <file>`: a `build-devrel/` output can be older than `HEAD`.

What the bench established about Windows and the loader (2026-10-10):

- **A disable asks every handle holder to let go** (query-remove). A bench that ignored it never saw the disable, and Windows asked the user to restart. The bench releases the Pod as Service does ([service §3.2](../service/03-macro-architecture.md)).
- **A disabled Pod keeps its device node, with problem code 22**; that is how a disable is told from an unplug. Windows sends two resume notifications on wake.
- **On the debug pipe, a Virtual Pod's write waits for the bench's read**, because the pipe is created with no buffer quota. Stopping reads therefore stalls it to `ServiceUnavailable`, exactly as on USB.
- **`picotool load -p <n> -v -x` is the trial boot**, and `info -a` reports the partition that booted last. picotool does not list Auris's own binary-info entries ([§10.8](10-firmware-update.md)).

## 11.3 The suite

Named scenarios, each a script of steps — send, expect, expect-none, wait, delay, assert — recorded as it runs with its time, the frames it covers and its outcome. Each starts from one baseline: every helper policy off, no shaping, the Control IN pipe read, the invariant checker on and cleared. It passes when every step held and the checker found nothing. `dotnet test` runs every scenario that needs no real Pod against a Virtual Pod; `ctl <name> suite run` runs them against whatever is attached.

| Scenario | What it holds the firmware to |
|---|---|
| `handshake-introduction` | The Pod only answers; not controllable until told it is paired and available; introduced as `PodName` → `AudioName` → `StateSync`; no echo (§2.7) |
| `injection-bracket` | An injection is one bracket, provisional until confirmed |
| `echo-filtering` | A `StateSync` inside a real gesture has its volume dropped (§2.7) |
| `resync-unanswered` | Asked once; answered, it settles; unanswered, the second request, no brackets, recovery on any `StateSync` (§2.8) |
| `service-loss` | A host that stops reading: the stall verdict, one `ReconnectRequest` once it reads again, otherwise silence until a handshake revives it (§2.7) |
| `service-stopping` | `WaitingHandshake`, silent until the next handshake |
| `identity-name` | Names taken without an answer, cut to 24 bytes, cleared by every handshake |
| `handshake-rejected` | Quiet and uncontrollable until a fresh `HandshakeRequest` |
| `malformed-frames` | Junk drops the rest of its transfer and nothing else; coalesced frames are each handled |
| `duplex-load` | Brackets well-formed and the Pod confirmed under an external feed and back-to-back injections; a burst ends on its last value (§2.9) |
| `loader-entry` (real Pod) | `EnterLoader` acknowledged, the same serial in the loader, the same firmware after a reboot ([§10.2](10-firmware-update.md)) |
| `trial-boot-fallback` (real Pod) | An unconfirmed trial falls back on the next normal boot ([§10.5](10-firmware-update.md)); writes the slot that did not boot last, so it runs only with `firmware=<file.uf2>` |

**Every assertion is on the wire or in the bench's state**, so a scenario means the same on both targets. The Pod's own state (link, sync state, names) is read only through an optional probe, which only a Virtual Pod has; on hardware those steps are recorded as skipped and the scenario stands on the wire alone.

**An injection cannot test echo filtering.** Core 1 replays an injection as `ChangeStart`, the delta and `ChangeEnd` in one instant, so nothing can land inside the bracket. Only a real gesture can: a Virtual Pod's touch input plays one, and on a real Pod the trace asks a person to drag the arc.

**Hardware run, 2026-10-11** (firmware 0.8.0 Dev-Release): all twelve passed, `echo-filtering` with a person dragging, `trial-boot-fallback` with a trial in slot A falling back to slot B.

## 11.4 What it does not cover

- **Bus events** — disable, sleep, replug. The device layer follows them, but they need a person or Device Manager, so no scenario drives them.
- **A write cut at a chosen sector**, which picotool cannot do (§11.1).
- **The Pod's screen.** On hardware, what only the panel shows is not asserted (§11.3).
- **Bulk transfers as scenarios.** The bench has no typed Bulk layer yet; transfers are driven by hand: `read start 0x82` reads the Bulk IN pipe, `raw <hex> pipe=0x02` writes a whole transfer (header and payload), and the reply's bytes are in `trace.jsonl` (`rx`, `pipe 0x82`). That is how the firmware's transfer was checked on 2026-10-12 ([§2.3](02-usb-transport.md)).
- **Service itself.** The bench checks the Pod against the protocol; Service's side is tested by its own suite with Virtual Pods ([service §9](../service/09-debug-bridge.md)).
