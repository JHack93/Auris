Support test apps — handoff (Virtual Pod done, PodTestBench next)
Belongs to: service §9 (debug bridge, Virtual Pod), pod §2.9 / §8 (bench, duplex campaign); the shared principles should end up in a chapter of their own once the bench is done.

## Where things stand (2026-10-10)

- **Virtual Pod — done**, commit `735c714`. An emulator of the Pod firmware's logic, for testing Service without hardware: service §9.1–§9.3 is the reference, `tools/debug/Auris.VirtualPod/README.md` the quick start. 39 tests in `tests/Auris.VirtualPod.Tests`, two end-to-end flow tests in `tests/Auris.Service.Tests/DebugBridge/DebugBridgeFlowTests.cs` (`EmulatedPod_*`), verified live against a dev Service and a real capture endpoint.
- **PodTestBench — next session.** `tests/Auris.PodTestBench` today: a console that talks to a *real* Pod over WinUSB (`PodDevice.cs` CsWin32 WinUSB, `ServiceSimulator.cs` a few Service-like replies and the duty-cycle generators, `InvariantChecker.cs` wire rules, `Program.cs` the command loop, `TimestampedWriter.cs`). README in the project folder.
- Open items left by the Virtual Pod session: Virtual Pod GUI, the debug-pipe handshake timeout (service §14).

## What PodTestBench becomes (user, 2026-10-10)

**An SDK and testing suite for testing and debugging the real Pod without running Auris Service — not an emulator of Service.** Service is already a Windows app; emulating it would only produce a second copy of it. So, unlike Virtual Pod:
- No port of `PodLink`/`AurisPair`. The bench speaks the protocol to the Pod and does exactly what the test or the user asks; Service-like conveniences (identity-then-state ordering, answering a resync) are helpers the SDK offers, not a simulated Service running on its own.
- **The SDK covers every state a real Pod can be in, not only the happy path** (user, 2026-10-10): anything a real Pod does is expected and handled, so the agent can use the tools fully in any situation. At least:
  - **running Auris firmware**: enumerated as `VID_1209&PID_4155`, before/after handshake, rejected (protocol mismatch), Release vs Dev-Release build (what each accepts), Unanswered, service-loss detected;
  - **in the boot ROM loader** (`VID_2E8A&PID_000F`, same serial, pod §10.2): found and identified, inspected, written (picotool or its own path, as Service's update driver does, service §23), rebooted back; a Pod that went to the loader from `EnterLoader` is followed across the re-enumeration by serial;
  - **trial boot after an update**: confirming the image (a `StateSync`) or deliberately withholding it to exercise the fallback to the other slot;
  - **plug/unplug, disable/enable, sleep/resume, a Pod held by another process** (the installed Service): detected and reported clearly, never a hang or a raw Win32 error;
  - **firmware older than the current protocol** (legacy Handshake without `BuildType`, pre-try-before-you-buy images): recognised and reported the way Service reads them (service §16.2, §23.4).
  Each state is visible in `state`, waitable with `wait`, and has the commands that make sense in it.
- **The agent can step into any part of the communication** (user, 2026-10-10) — to control, diagnose, stage scenarios and test behaviours. Every layer is reachable, not only the top one:
  - **USB/device**: enumerate, open/close, read descriptors and pipes, reset, observe arrival/removal, hold or release the device;
  - **transfers**: send raw bytes on any pipe (Control and Bulk), read raw, stop reading (so the Pod's IN transfers stall, as with a dead Service), delay, drop, duplicate or reorder what goes out;
  - **frames**: typed send/receive of every catalog message, malformed and out-of-order frames, frames before the handshake, coalesced transfers;
  - **session**: handshake (accept, reject, ignore, answer late), state/identity/name pushes, injections, resync answering policy, `ServiceStopping`, a Service that vanishes without one;
  - **loader and update**: enter, inspect, write, reboot, confirm or withhold on trial boot;
  - **scenarios**: composable, scriptable sequences of the above with timing, assertions and recorded traces, runnable one-shot from `ctl` or as suite tests;
  - **observation everywhere**: every layer reports into the same trace and `state`, so a failure can be located at the layer it happened in.
  Defaults behave sensibly (a Service-like session on request), but nothing is hidden behind them — each default is just a helper over the lower layers the agent can also call directly.
- Its product is **an SDK** (find and open a Pod in whatever state it is, send/receive typed frames, await a frame or a condition, observe and record traffic, drive the loader and the update path) **plus a suite of scripted tests** against the real Pod built on that SDK (handshake, brackets from injection, echo filtering, resync and Unanswered, service-loss detection, `ServiceStopping`, identity/name, loader entry, trial-boot fallback, duplex/load generators), plus an interactive/agent front end on the same SDK.

## Principles to carry over (from the Virtual Pod work, minus emulation)

The user's brief for these tools: *modular and scalable, rebuilt from the ground up if needed; a GUI cheap to add later; easy for the agent to control and diagnose, since the tool exists to serve testing; the user does not want to spend time deciding on it — follow Claude's recommendations, make it most useful for Claude.*

1. **Layered and modular.** A transport seam at the bottom (WinUSB today; the Virtual Pod debug pipe is a natural second transport, letting the SDK and suite run with no hardware and letting the bench and Virtual Pod test each other), a threadless protocol/session layer above it, front ends on top (test suite, interactive console, control pipe). Nothing above the transport knows which one it has.
2. **Deterministic where it can be.** Logic takes an injected clock and transport, so the SDK's own behaviour is unit-tested in milliseconds without a Pod; only the suite against hardware runs in real time.
3. **Agent-first control surface** (same shape as Virtual Pod, so one habit serves both): a named control pipe, current user only; one command line in → one JSON line out; a `ctl` one-shot client exiting non-zero on failure; `watch` to stream; `shutdown` for a graceful stop; the console takes the same commands.
4. **Diagnosable by construction.** `state` as one JSON document (link, last frames, counters, what the Pod last reported); `wait`/`expect` that is event-driven over any state path or "next frame matching X", with a timeout error saying what actually happened; a timestamped trace of every frame in both directions, as a tail in memory and a JSONL file.
5. **Actions return when they are done**: a command that sends something returns after the transfer completed (and, where it asks for one, after the Pod's answer arrived or the wait timed out), so a script never races the device.
6. **A GUI is a client**: if one is ever wanted, it uses the same control pipe and draws `state`/`watch`; no logic of its own.
7. **Generators and checkers are named, opt-in modules** (the duty-cycle generators, the invariant checker), not behaviour baked into the session.
8. **Say what it does not cover**, in its chapter.
9. **Verification standard**: unit tests of the SDK, the suite run on the real Pod (Dev-Release firmware), the full solution in all three configurations, and a live session driven only through the control surface.

(Emulator-only principles from Virtual Pod that do **not** apply here: porting the counterpart file for file, mirroring its threads, a published view model.)

## Next session, in order

1. **Read**: the bench's five files and README; Service's loader and update driver (service §23, the picotool/loader code under `src/Auris.Service`) and memory note "Pod firmware update" for the test-rig traps (enter-loader, picotool at 0x0, nested lockout); service §16 (protocol), §3.6 (brackets, echo), §6.5 (flags), §16.4/§16.7 (identity/name ordering), §23 (firmware update); pod §2.7–§2.9 (link behaviour and the duplex campaign the generators came from), pod §10 (loader, trial boot).
2. **Known bug** (pod §8): `InvariantChecker.VolumeStepBp = 800` comes from `interaction_sim.c`'s fixed delta, deleted in `cd96cc5`. Real touch sends absolute percent values (100 bp granularity, any jump) and injections carry an absolute target. Replace it with rules that hold for real input: every `VolumeChanged`/`MuteToggled` inside a bracket, volume a multiple of 100 bp within 0–10000, no frame before the session's `Handshake` answer, the confirmation after `ChangeEnd` matching the last value sent when the test confirms it. Close the pod §8 item.
3. **Plan the restructure** (non-trivial, root §10.3: plan first and wait for a go-ahead): SDK library + test suite project + host/CLI, the transport seam, what moves where from the five current files, which existing commands map to SDK calls and which become suite tests. Flag that the bench stays independent of `Auris.Service` (depends on `Auris.Contracts` only) — that independence is what makes it a check on Service's assumptions.
4. **Hardware**: enumerate the Pod live (`Get-PnpDevice -PresentOnly`, `VID_1209&PID_4155`), flash/keep the Dev-Release build (pod §7.2), drive it yourself, ask the user only for physical touches. The installed Auris Service must not hold the Pod while the bench runs — stop it gracefully and restart it after.
5. **Docs**: a home chapter for the bench (pod §2.9 or a new section), its README, and a chapter for the shared principles above so this file can be deleted.
