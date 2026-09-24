# Hardcoded values survey (backlog D3, 2026-09-24)

Read-only survey of magic values that affect protocol or architectural behaviour, for the user to decide line by
line under D3's rule: *every such value is a Dev-Release tunable — never a user setting, ideally not an unreachable
constant.* "Proposed" is a suggestion only. Nothing here is decided; strike or annotate rows as they are, delete the
file when every row has an answer. Pure visual values (CSS, animation) and test code were skipped. Line numbers are
as of the survey and will drift.

Proposed values: **dev** = Dev-Release tunable · **const** = keep a constant · **deploy** = deployment configuration
(`appsettings.json`) · **pod-deferred** = Pod calibration, deferred until the Bulk data channel works (root §5.3).

## Built 2026-09-24

Everything decided below is implemented, except as noted here:
- **`MaxLineBytes` is a Service-only setting, not mirrored.** The decision assumed Nexus also enforces the limit;
  it does not (it reads replies with an unbounded `StreamReader`). With nothing to keep in step, it became
  `pipe-max-line-bytes`, restart-required, on Service alone.
- **The SCM restart path is unexercised.** It needs an installed build.

## Decided by the user, 2026-09-24

- **Service → developer settings, all four groups:** shutdown timing (host cap + the four phase hints), queues and
  capacities (session outbound queue, Pod outbound frame queue, `list-rejected`), close/drain timeouts (pipe writer
  drain + flush, Pod detach drain, WinUSB close drain, debug-bridge preamble), audio lineage depth.
- **Shutdown cap raised to cover the hints** (≥ their sum), still to be measured later (Service §8).
- **Nexus → developer settings, all four groups:** startup waits (initialising retry delay and total budget, Windows
  service start wait), reconnect backoff multiplier, stop waits (supervisor, read loop), trace history size.
- **`MaxLineBytes` → a mirrored setting**, declared once in `Auris.Contracts` like the logging settings, Service's value
  authoritative, restart on both sides.
- **Settings read at construction are marked "takes effect after a restart"** rather than made live.
- **Pod TX queue and core rings stay constants** — static array sizes, not safely calibratable live. The Pod deferred
  list is the existing touch/gesture table only (`input_tunables.c`, plus the arc touch band).
- **Restart-required settings never take effect early (user, 2026-09-24).** Each component reads them once at
  startup and runs on those values until restarted; a saved new value is pending, not applied. `get-setting`
  reports the running and the saved value (a `SettingInfo` addition, `Auris.Contracts`), so a pending restart is
  visible from any client and survives Nexus being reopened.
- **Saving one prompts to restart now**, restarting only what is needed: a Service setting → Service (Nexus just
  reconnects); a mirrored/interop setting (the pipe line limit) → both; a Nexus-only one → Nexus. Nexus restarts
  Service through the SCM (the rights Setup grants, Nexus §3.4) and relaunches itself, the new process waiting for
  the old one to release the single-instance lock. **Later** leaves a persistent "Restart pending — Restart now"
  banner, and changed rows show the pending value. A Debug build (Service under `dotnet run`, not the SCM) says the
  Service must be restarted by hand and offers only the Nexus restart.
- **The host shutdown cap cannot be a runtime setting**: the host reads it before `settings.json` is loaded. It
  becomes deployment configuration (`Auris:ShutdownTimeout`, raised to 20 s) — flagged to the user.
- Everything not listed stays a constant. The survey was a full sweep; anything further found while building is
  flagged rather than added silently.

## Already exposed — no decision needed

Service `log-verbosity`, `log-retention-days`, `log-max-file-size-mb`, `event-log-verbosity`, `change-timeout-ms`,
`require-active-console-session`; Nexus `DevConnectionSettings` (connect/command timeouts, reconnect delay, cap and
attempt count); Pod tunables `resync-timeout-ms`, `service-stall-timeout-ms`, `resync-grace-ms`. Deployment config:
pipe name, WinUSB handshake timeout (3 s), debug-bridge handshake timeout (10 min).

## Auris.Contracts

| Where | Value | Controls | Kind | Proposed |
|---|---|---|---|---|
| `ControlMessages.g.cs` (generated) | version 1, frame 64, header 1, volume scale 10000, alias 24 | Wire format | protocol, cross-side | const |
| `Protocol/PodIdentity.cs:25-30` | VID 0x1209 / PID 0x4155, serial ≤ 126 | USB device matching | protocol, cross-side | const |
| `Pipe/PipeProtocol.cs:23` | `MaxLineBytes` 8192 | Longest pipe line | protocol, Nexus↔Service | dev |
| `DebugBridge/DebugBridgeProtocol.cs:18,26` | `.VirtualPod`, preamble ≤ 260 | Debug bridge | protocol | const |

## Auris Service

| Where | Value | Controls | Kind | Proposed |
|---|---|---|---|---|
| `Hosting/ServiceCollectionExtensions.cs:32` | 15 s | Host `ShutdownTimeout` | architectural | deploy |
| `Hosting/ShutdownCheckpoint.cs:69-79` | 8 / 3 / 3 / 3 s | SCM wait hints per shutdown phase — **sum 17 s exceeds the 15 s host cap above**; all guessed, never measured (§8) | architectural | dev |
| `Diagnostics/ServiceDiagnostics.cs:22` | 64 | `list-rejected` capacity | architectural | dev |
| `Pipe/UiPipeSession.cs:17` | 1024 | Outbound queue per session | architectural | dev |
| `Pipe/UiPipeSession.cs:77,111` | 2 s / 2 s | Writer drain and final flush on close | implementation | dev |
| `Pods/PodLink.cs:18` | 1 s | Pod outbound drain on detach | architectural | dev |
| `Pods/PodLink.cs:106` | 64, drop-oldest | Pod outbound frame queue | architectural | dev |
| `Discovery/Usb/WinUsbPodTransport.cs:162,169` | 2 s × 2 | USB transport close drain | architectural | dev |
| `Discovery/DebugBridge/DebugPipePodDiscovery.cs:22` | 5 s | Debug-bridge preamble timeout | protocol | dev |
| `Discovery/CoreAudio/WindowsCoreAudioSystem.cs:29` | 4 | Ancestor depth of the hardware-lineage walk (§17.3) | architectural | dev |
| `Settings/SettingsManager.cs:26` | schema 1 | `settings.json` schema version | architectural | const |
| Pipe buffers, stream/scratch buffers, USB descriptor constants, unbounded actor mailboxes (by design, §4), 0–100 command ranges | — | — | implementation | const |

## Auris Nexus

| Where | Value | Controls | Kind | Proposed |
|---|---|---|---|---|
| `Client/NexusClient.cs:278` | ×2 | Reconnect backoff multiplier | architectural | dev |
| `Client/NexusClientOptions.cs:36` | 250 ms | Retry delay while Service is initialising | protocol | dev |
| `Client/NexusClientOptions.cs:38` | 30 s | Total wait while Service is initialising | protocol | dev |
| `Client/NexusClient.cs:619` | 2 s | Supervisor stop wait | architectural | dev |
| `Client/NexusPipeConnection.cs:209` | 2 s | Read-loop stop wait | architectural | dev |
| `Startup/StartupSequence.cs:51` | 20 s | Wait for the Windows service to start | architectural | dev |
| `Trace/TraceLog.cs:28` | 2000 | Trace entries kept | architectural | dev |
| `Startup/ServiceStarter.cs:15` | `AurisService` | Service name (must match Setup) | architectural | const |
| `Theming/ThemeService.cs:20`, `Settings/MirroredSettings.cs:14` | 2 s, `nexus.` | Theme page timeout, local-key prefix | implementation | const |

## Auris Pod (firmware)

| Where | Value | Controls | Kind | Proposed |
|---|---|---|---|---|
| `auris_link.c:33` | 16 | TX frame queue depth (§16.5: the backlog it permits is rate-dependent) | architectural | dev (Pod) |
| `ui/input_tunables.c:11-16` | tick 2 ms, read 5 ms, tap-cancel 40 px, arc gap 12°, arc rate 3600, contact confirm 100 ms | Touch/gesture — the last four shape what goes on the wire | Pod calibration | pod-deferred |
| `ui/main_screen.c:39` | 14 | Touch band around the arc | Pod calibration | pod-deferred |
| `ui/main_screen.c:164` | 100 | Arc resolution (volume quantisation) | protocol-adjacent | const |
| Watchdog 1500/250 ms, flash lockout 250 ms, flash layout, settings layout, USB endpoints/sizes/interval, firmware version, ring capacity, display/touch driver timings, display defaults | — | — | architectural / implementation | const |

## Cross-side constraints

1. Protocol version, frame size, header, volume scale and alias length are generated for both sides from one schema.
2. Frame size 64 = Pod endpoint size 64 (one frame per packet); raising it means new endpoints or the Bulk channel.
3. VID/PID, serial limit and endpoint addresses: `PodIdentity.cs` ↔ Pod `usb_descriptors`.
4. Pod tunable defaults and range: `tunables.c` ↔ `PodTunables.cs` (a copy, reported only — §19.1).
5. WinUSB handshake timeout (3 s) must exceed the Pod's reply latency.
6. `change-timeout-ms` (1500) vs the Pod's resync wait (2000): a calibration guideline, never enforced (§18.2).
7. Pipe name and `MaxLineBytes` shared by Nexus and Service; Service pipe buffers (64 KiB) must hold one line.
8. `AurisService` name shared by Nexus, Service and Setup.
9. Shutdown: the 15 s host cap is below the 17 s sum of phase hints.
10. Pod: flash lockout and display init must stay under the 1500 ms watchdog.
