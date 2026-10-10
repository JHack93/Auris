# Pod Test Bench

An SDK and a front end for testing and debugging a real Auris Pod without Auris Service — not an emulator of Service. The bench speaks the control protocol to the Pod at whatever layer it is asked to: raw transfers, typed frames, or a Service-like session from opt-in helpers. Every layer reports into one trace and one `state` document. It depends on `Auris.Contracts` only, never on `Auris.Service`, so it can check Service's assumptions about the Pod.

Projects:
- `tests/Auris.PodTestBench.Sdk`: the SDK. Transports (WinUSB to a real Pod, the debug pipe to a Virtual Pod), the message catalog, the session tracker, the invariant checker, the outbound shaper, waits, and the Service-like helper.
- `tests/Auris.PodTestBench`: this front end. A console and a control pipe on the SDK, with no logic of its own.
- `tests/Auris.PodTestBench.Tests`: the SDK's tests, against fakes and an in-process Virtual Pod.

## Running it

A real Pod (stop the installed Auris Service first: WinUSB gives the Pod to one process at a time):

```
dotnet run --project tests/Auris.PodTestBench -- run [--serial <serial>]
```

A Virtual Pod, with no hardware. The bench hosts the debug pipe Service would host, and Virtual Pod connects to it:

```
dotnet run --project tests/Auris.PodTestBench -- run --pipe
dotnet run --project tools/debug/Auris.VirtualPod -- run --serial VPOD-1 --pipe Auris.PodTestBench
```

By default the bench behaves like Service: it handshakes each Pod as it attaches, introduces it, confirms each bracket as asked, and answers every `ResyncRequest`. `--raw` starts with every policy off, so the bench sends only what it is told to. The console prints the trace and takes commands. `--name` names the control pipe; it defaults to the serial, or `bench`. The trace is also written to `%LocalAppData%\Auris\PodTestBench\<name>\trace.jsonl` unless `--trace` names another file.

## Controlling it

From any shell, one command at a time:

```
Auris.PodTestBench ctl bench state session
Auris.PodTestBench ctl bench send SetVolume Volume=4250
Auris.PodTestBench ctl bench expect ChangeEnd timeout=3000
Auris.PodTestBench ctl bench wait session.synced.volume=4250
Auris.PodTestBench ctl bench shutdown
```

The control pipe is `\\.\pipe\Auris.PodTestBench.<name>`, current user only, the same shape as Virtual Pod's:
- one command line in, one JSON line out (`{"ok":true,"result":…}` or `{"ok":false,"error":"…"}`);
- `ctl` exits non-zero on failure;
- `watch` streams the trace;
- `shutdown` stops the bench gracefully.

`help` lists every command. In short:
- **Reading**: `state [path]`, `trace`, `frames`, `violations`.
- **Waiting**:
  - `wait <path op value>…` re-checks on every change.
  - `expect <frame match>` returns the first matching frame since the last sending command began, so the answer to a send is never missed.
  - A timeout says what was there instead.
- **Sending**: `send <Message> [Field=value]…` builds any catalog message; `raw <hex>` sends exact bytes; `connect` performs a Service-like handshake.
- **The Service-like helper**:
  - `service on|off|state|audio-name|pod-name|introduce|sync`, which sends `PodName`, then `AudioName`, then `StateSync`, on Service's triggers;
  - policies for the handshake (accept, reject, delay), the post-`ChangeEnd` resync (match, diverge, delay, off) and answering `ResyncRequest`;
  - generators: an external feed held during brackets, and a mid-bracket probe.
- **Transfers and USB**:
  - `read stop|start`: stopping reads leaves the Pod's frame in flight and leads to its stall verdict, over WinUSB and over the debug pipe alike;
  - `shape` drops, delays, duplicates or holds (reorders) outgoing frames;
  - `control`, `descriptor`, `pipe reset|abort` work on a real Pod only.
- **Checks**: `check on` starts the invariant checker. Its rules hold for real input: bracket structure, whole-percent volumes unless injected, no frame before the handshake beyond one orphan, no bracket before the session is controllable, and confirmations matching the bracket when the resync policy confirms as asked. `check rule <name> off` switches one rule off.
- **Devices**: `devices`, `open [serial]`, `close`.

## Not covered yet

Detecting Pod arrival and removal by itself, the boot ROM loader, trial boots and the scripted suite are the next steps of the restructure (`docs/clipboard/support-test-apps.md`).
