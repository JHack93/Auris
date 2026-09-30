# Discovery-source runtime failure detection — NEXT TO DEVELOP

Status: **designed with the user 2026-10-01, not started.** Next piece of work after PC 0.4.0-beta.1. Closes
`src/Auris.Service/CLAUDE.md` §14 ("Runtime failure detection for discovery sources, and then a
`source-health-changed` event") and the event parked in §21. Per root §10.3, re-check this plan against the code
before building; it was written from a read of the sources on 2026-10-01.

## The problem

A discovery source's health (`ServiceDiagnostics`, `health`) is recorded only at startup and on a `re-enumerate`
retry. Nothing notices a source that dies while running, so `started: true` means *started*, not *alive*. Worse,
`re-enumerate` retries `StartAsync` only for a source recorded as not started, so a source that died is
re-enumerated on its dead native object and never restarted.

## Decisions (user, 2026-10-01)

- **Recovery is automatic** for Core Audio: the service rebuilds the source when Windows Audio comes back, with no
  user action. `re-enumerate` stays as the manual path and must also restart a dead source.
- **Health gets a `state` field** — a wire-contract change in `Auris.Contracts` (`DiscoverySourceInfo`), which Nexus
  follows. Proposed values: `running`, `failed-to-start`, `died` (plus a timestamp of the last transition). Whether
  `started`/`error` are kept beside it or replaced is to settle when building (nothing outside Nexus consumes them).
- **Detection only from error signals already on the path — never polling** (root §4.1).

## What each source can die of (read from the code 2026-10-01)

| Source | Realistic runtime death | Signal on the path |
|---|---|---|
| `core-audio` | **Windows Audio service (AudioSrv) restart** — driver update, `Restart-Service audiosrv`, crash. The `IMMNotificationClient` registration dies with the old AudioSrv; no more callbacks | COM failures from enumerate/describe/open/volume calls. Expected HRESULTs (**unverified**): `RPC_E_DISCONNECTED` 0x80010108, `RPC_S_SERVER_UNAVAILABLE` 0x800706BA, `AUDCLNT_E_SERVICE_NOT_RUNNING` 0x88890010 |
| `debug-bridge` | Accept loop gives up when it cannot create another pipe instance (`DebugPipePodDiscovery.cs`, the "no further Virtual Pods will be accepted" `LogError`, then `return`) | Explicit, already logged — only unwired |
| `winusb` | Essentially none: `CM_Register_Notification` has no documented way to die; `ProcessAsync` catches per event | `EnumeratePresent` throwing on re-enumerate; the loop task ending unexpectedly (observe by continuation, not polling) |
| simulation | None | None |

## A real bug found while reading (fix as part of this)

`WindowsCoreAudioSystem.TryDescribeActive` catches **every** `COMException` and returns null ("endpoint gone"). After
an AudioSrv restart, the next endpoint failure (`AudioLink` → `ReportUnavailable` → `Refresh` →
`TryDescribeActive`) therefore reports a **false departure**: the pair suspends, and since the notification client
is dead nothing re-announces the endpoint. Server-gone HRESULTs must throw a distinct exception instead, so they
become "source died", never "endpoint departed". Same review for `EnumerateActiveEndpointIds` and `Open`
(`CoreAudioEndpointControl.IsEndpointFailure`).

## Proposed shape

1. **Sink callback** `OnSourceFailed(string name, string error)` on `IPodDiscoverySink` and `IAudioDiscoverySink`
   (implemented by `PodWatcher`/`AudioWatcher`, `Discovery/Watchers.cs`). A source calls it from the error it just
   observed. The watcher records it (`ServiceDiagnostics`, new `SourceDied`) and posts to the Orchestrator, which
   broadcasts **`source-health-changed`** (new `PipeEventNames` entry; also on recovery). A matching
   `OnSourceRecovered` for automatic recovery.
2. **Distinct server-gone exception** in `WindowsCoreAudioSystem` (bug above); `CoreAudioBackend` turns it into
   `OnSourceFailed`, stops treating endpoints as departed, and marks itself dead.
3. **Restartable sources.** `StopAsync` then `StartAsync` must work: today `CmDeviceInterfaceMonitor.Start` and
   `WindowsCoreAudioSystem.Start` throw "already started/registered", `WindowsCoreAudioSystem` caches its
   enumerator (a new one is needed after AudioSrv restarts), and the backends' channels are completed on stop.
   `re-enumerate` (`ReenumerateSourceAsync`) then restarts a source whose state is not `running`.
4. **Automatic AudioSrv recovery.** Watch AudioSrv's state through the SCM: `NotifyServiceStatusChange`
   (event-driven; needs an alertable thread for its APC — a dedicated thread in `SleepEx(INFINITE, TRUE)`), or an
   equivalent event-driven mechanism if one proves simpler. On `SERVICE_RUNNING` after a death: restart the
   source and re-enumerate, then the normal reconciliation (§17.2) re-binds endpoints and pairs resume.
   **New native mechanism — flag it per root §10.2** before adding. Needs `SERVICE_QUERY_STATUS` on AudioSrv under
   `NT SERVICE\AurisService` (expected granted to authenticated users; verify).
5. **Debug bridge**: call `OnSourceFailed` where the accept loop gives up.
6. **Nexus**: render `state` in the Discovery sources diagnostics and react to `source-health-changed`
   (`UiText.resx` has "Discovery sources"; string contract rules, `src/Auris.Nexus/CLAUDE.md` §9).
7. **Docs**: Service §14 (close), §15.4 (`health` row, event list), §21 (the event), §3.3 (Audio Watcher death and
   recovery); Nexus §4 event list.

## Verify first (before writing the Core Audio half)

The HRESULT list above is a guess. Measure it: with a Development Service running and a Pod paired, the user runs
elevated `Restart-Service audiosrv` (also try `Stop-Service` then later `Start-Service`), and we read what every
Core Audio call returns, whether `IMMNotificationClient` callbacks really stop, and whether the old enumerator is
unusable after restart. A throwaway brick in `tools/debug/` is fine for this. Plumbing, the debug-bridge part and
the DTO change do not depend on it.

## Tests

Through the existing seams (`ICoreAudioSystem`, `IUsbDeviceInterfaceMonitor`, fake sources as in
`DiagnosticsTests`): a fake Core Audio system that starts throwing `RPC_E_DISCONNECTED` → source `died`, event
pushed, **no** endpoint departure, pair not suspended by a false departure; recovery signal → `running`, endpoints
re-bound, pair operational; `re-enumerate` restarts a dead source; debug-bridge give-up → `died`.
