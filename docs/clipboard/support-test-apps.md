Support test apps — handoff (PodTestBench phases 1–4 done, docs next)
Belongs to: service §9 (debug bridge, Virtual Pod), pod §2.9 / §10 (bench, duplex campaign, firmware update); the shared principles should end up in a chapter of their own once the bench is done.

## Where things stand (2026-10-11)

- **Virtual Pod — done**, commit `735c714` (service §9.1–§9.3).
- **PodTestBench — restructured into an SDK, phases 1–4 of 5 done.** It is an SDK for testing and debugging the real Pod without Auris Service, not an emulator of Service. Four commits:
  - `feat(tests): add the Pod test bench SDK core`
  - `feat(tests): rebuild the Pod test bench front end on the SDK`
  - `feat(tests): follow the Pod through every device state and its loader`
  - `feat(tests): add the Pod test bench scenario suite` (phase 4)

  `tests/Auris.PodTestBench/README.md` is the quick start and the command overview; `help` lists every command.
- Projects (all in `Auris.slnx`, `Auris.Contracts` the only dependency):
  - `tests/Auris.PodTestBench.Sdk`:
    - `Transport/`: `IBenchTransport`, WinUSB (overlapped, every pipe, endpoint 0, query-remove release), and the debug pipe hosted for Virtual Pod (`--pipe <base>`).
    - `Protocol/`: the catalog by reflection over the generated structs, and the frame splitter.
    - `Session/`: the tracker.
    - `Checks/`: the invariant checker.
    - `Shaping/`: the outbound shaper.
    - `Observation/`: conditions and frame matches.
    - `Service/`: `ServiceHelper`, with opt-in policies and generators.
    - `Devices/`: `DeviceWatcher`, `PodFollower`, the CM and power monitors.
    - `Loader/`: `LoaderClient`, picotool by serial.
    - `PodBench`: the runtime; modules add sections to its one state document.
  - `tests/Auris.PodTestBench`: the front end: console, control pipe `\\.\pipe\Auris.PodTestBench.<name>`, `ctl <name> <command>`.
  - `tests/Auris.PodTestBench.Suite`: 12 scenarios (`PodScenarios`), `ScenarioContext` (the step vocabulary, recorded), `SuiteRunner` (baseline per scenario, policies restored), and two optional seams: `IPodProbe` (the Pod's own state) and `IPodHand` (a simulated finger). Both are a Virtual Pod's only.
  - `tests/Auris.PodTestBench.Tests`: 75 tests, on fakes and on an in-process Virtual Pod over a real pipe (`VirtualPodRig`), the suite's 10 `Any` scenarios included.
- `ControlFrameFormatter` moved to `Auris.Contracts` (shared by both tools). The pod §8 stale-checker item is closed; its outcome is in pod §2.9.

## Decisions taken (user approved the plan 2026-10-10)

- picotool for the loader, not a PICOBOOT client of the bench's own: it is independent of Service's writer. Limit: it cannot cut a write at a chosen sector.
- The bench lives under `tests/`. The front end is Service-like by default; `--raw` turns every policy off.
- `expect` with no `after=` starts where the last sending command began. A policy's own answer can overtake "after the last frame sent" (found live).
- Every number in a state document is an int, so readers can use `GetValue<int>()` (`ushort` in a `JsonValue` throws).

## Hardware facts from this session (to write into chapters in phase 5)

- On a disable, Windows asks every handle holder to let go (query-remove). A bench that ignored it never saw the disable, and Windows asked the user to restart. Fixed by `HandleNotification`.
- A disabled Pod keeps its device node with problem 22; that is how a disable is told from an unplug. Windows sends two resume notifications on wake (one is reported).
- The debug pipe created with no buffer quota makes a Virtual Pod's write wait for the bench's read. Stopping reads therefore stalls it to `ServiceUnavailable`, as on USB (`ReadStallsDevice`).
- `picotool load -p <n> -v -x` gives the trial boot; `info -a` reports the last booted partition. picotool does not list Auris's own build-type binary-info entry.
- **Another erase on confirm** (for pod §10.5 and service §23.3's tally): a same-version 0.8.0 trial confirmed in slot B erased slot A.
- The Pod now runs a local 0.8.0 Dev-Release build (`tools/release/build-pod-release.ps1 -Local`, `artifacts/pod-release/0.8.0-local/`) from slot B. Slot A is empty.
- `src/Auris.Pod/build-devrel/auris_pod.uf2` is a **0.7.9** image, not current HEAD. Check a binary's version with `picotool info -a <file>` before using it.
- The installed `AurisService` stops and starts without elevation (`Stop-Service`/`Start-Service`). Restart it after hardware work.

## Suite facts (2026-10-11, for the chapters)

- Hardware run on the real Pod (0.8.0 Dev-Release, slot B): all 10 `Any` scenarios and `loader-entry` passed, the probe steps skipped; `echo-filtering` with a person dragging. `trial-boot-fallback` passed too (user's go-ahead), with `artifacts/pod-release/0.8.0-local/Auris.Pod-0.8.0-dev-local.uf2`: trial in slot A (partition 0) booted, was never sent a StateSync, and the next normal boot fell back to slot B. Slot A now holds that unconfirmed 0.8.0 image; the Pod still runs from B.
- An injection cannot test echo filtering: Core 1 emits ChangeStart, the delta and ChangeEnd in one instant, so nothing lands inside. Only a real gesture can; hence `IPodHand`.
- Not covered by the suite: bus events (disable, sleep, replug). They need a person or Device Manager.

## Next session, in order

1. **Phase 5 — docs.**
   - A pod chapter for the bench (`docs/pod/11-test-bench.md` plus its row in `src/Auris.Pod/CLAUDE.md`), including what it does not cover.
   - The shared test-tool principles in a new root chapter (`docs/root/11-test-tools.md` plus its row in the root `CLAUDE.md`), from the principles below.
   - Rewrite the old-bench references in pod §2.9 (ServiceSimulator, TimestampedWriter, bench-hold.ps1) and pod §10.6 (`--reject-handshake`) to point at the new bench.
   - Add the erase-on-confirm data point to pod §10.5.
   - Update root §6 and service §15.1 (the layout).
   - Delete this file.

## Principles (from the Virtual Pod work, for the root chapter)

1. **Layered:** a transport seam at the bottom, threadless logic above it, front ends on top.
2. **Deterministic where possible:** an injected clock and transport.
3. **Agent-first control surface:** a control pipe, one line in and one JSON line out, `ctl`, `watch`, `shutdown`.
4. **Diagnosable:** one `state` document; waits triggered by events whose timeouts say what was there; a timestamped trace in memory and as JSONL.
5. **Actions return when done.**
6. **A GUI is only a client** of the control pipe.
7. **Generators and checkers are opt-in modules.**
8. **Say what the tool does not cover.**
9. **Verification:** unit tests, a hardware run, all three configurations, and a live session driven only through the control surface.
