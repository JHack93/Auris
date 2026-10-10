# Virtual Pod

An emulated Auris Pod for Auris Service's debug bridge: the Pod firmware's logic, ported to C#, running on two threads like the two cores, with the hardware replaced by the debug pipe, a screen model, touch commands and a JSON flash file. It answers the handshake, filters echoes, resyncs, goes Unanswered, replays injections and enters the loader exactly as the firmware does. The design and its limits are in [service §9.1–§9.3](../../../docs/service/09-debug-bridge.md).

It needs an Auris Service built with the debug bridge (the `Debug` configuration only) and started with `Auris:DebugBridge:Enabled = true` (on in the Development environment):

```
dotnet run --project src/Auris.Service
dotnet run --project tools/debug/Auris.VirtualPod -- run --serial VPOD-1
```

Then, from any shell:

```
Auris.VirtualPod ctl VPOD-1 state
Auris.VirtualPod ctl VPOD-1 wait view=Controls timeout=5000
Auris.VirtualPod ctl VPOD-1 drag-volume 20 60
Auris.VirtualPod ctl VPOD-1 tap mute
Auris.VirtualPod ctl VPOD-1 trace 30
Auris.VirtualPod ctl VPOD-1 shutdown
```

`help` lists every command. The same commands can be typed at the `run` console. `ctl` lives next to the built `Auris.VirtualPod.exe` (`bin/<config>/net10.0-windows/`).

Projects:
- `Auris.VirtualPod.Firmware` — the ported firmware, threadless, behind board seams.
- `Auris.VirtualPod` — the device runtime (cores, emulated USB bus), the control pipe and the CLI.
- `Auris.VirtualPod.Client` — the raw debug-pipe client and frame formatter, also used by `tests/Auris.Service.Tests` for wire-level scenarios.
