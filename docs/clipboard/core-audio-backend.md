# Core Audio backend

Real audio endpoint control + notifications — currently a no-op placeholder
(`CoreAudioBackend` logs a warning and detects nothing; audio stays fully
simulated, `src/Auris.Service/Simulation/SimulatedAudio.cs`).

**Test device** (covers both flows with one physical unit): **Logitech
G635 / G633s** gaming headset — exposes a capture endpoint (mic) and a
render endpoint (headphones/software surround), so both input and output
control paths can be exercised without two separate devices. Keep this note
for whichever session actually wires up hardware verification.

See: src/Auris.Service/CLAUDE.md §3.3 (Audio Watcher), §3.5 (AudioLink), §3.14
(deferred echo-suppression refinement), §4.1 (no blocking I/O inside a
mailbox), §6.4 (activation asymmetry), §10.4 (soft-error handling
precedent), §15.6 (backlog table), §17 (audio endpoint identity — the
ratified design this file used to hold); root CLAUDE.md §4.1 (CsWin32
interop mandate); docs/clipboard/audio-endpoint-identity.md (identity
sub-topic, resolved — closed-questions summary only, full design in §17);
docs/clipboard/winusb-backend.md (sibling backend — same Done/Decide/Verify
shape, used as the template here).

## Scope

What "real" means for v1, matching root §2's "identical behavior regardless
of device type": master volume (scalar, 0.0–1.0) and mute, for one endpoint
at a time, Render and Capture alike. Explicitly out of scope: per-channel
volume, app/session-level volume (`ISimpleAudioVolume`), metering
(`IAudioMeterInformation`), and default-device-role tracking — association
is always to one fixed endpoint, never "whatever Windows currently calls
default."

## Implementation choices (no user decision needed)

Analogous to the WinUSB backend's own internal choices (overlapped I/O,
thread-pool-bound handle, etc.) — technical means to an already-agreed end,
not new architecture:

- COM apartment: initialize MTA (`CoInitializeEx(COINIT_MULTITHREADED)`)
  once per process at Audio Watcher startup — a Windows Service has no
  message pump, and Core Audio's own guidance is MTA-safe; a dedicated STA
  + pump thread would add complexity for no benefit here.
- One shared `IMMDeviceEnumerator` (created once, kept for process
  lifetime) backs both discovery (`EnumAudioEndpoints`) and per-endpoint
  activation (`GetDevice(id).Activate<IAudioEndpointVolume>`).
- `IMMNotificationClient` registered once (`RegisterEndpointNotificationCallback`),
  before the bootstrap enumeration pass — mirrors the USB Watcher's own
  register-then-enumerate rule (§7 step 2). Handles `OnDeviceAdded`/
  `OnDeviceRemoved`/`OnDeviceStateChanged`; `OnDefaultDeviceChanged` is a
  required interface member but a no-op, per the out-of-scope note above.
- `IAudioEndpointVolumeCallback` registered per-endpoint only while that
  `AudioLink` is active (§6.4) — symmetric to the existing `Subscribe`/
  dispose shape already declared on `IAudioEndpointControl`.
- Both callback interfaces run on an arbitrary RPC thread and must not
  block — already reflected in the existing doc comment on
  `IAudioEndpointControl.Subscribe`; callbacks just post into a mailbox.
- COM interop via CsWin32 (root §2/§4.1 already mandates this for Core
  Audio) — `Windows.Win32.Media.Audio` metadata is expected to cover
  `IMMDeviceEnumerator`, `IMMNotificationClient`, `IAudioEndpointVolume`,
  `IAudioEndpointVolumeCallback`. Coverage itself is a verify item below,
  not a design choice.
- A COM fault on a since-removed/disabled endpoint (`AUDCLNT_E_DEVICE_INVALIDATED`,
  or a generic `COMException`) is treated as a discovery-level departure —
  `AudioLink` surfaces it exactly as if `OnEndpointDeparted` had fired.
  Unlike a malformed Pod frame (§10.4), an endpoint has no "still connected
  but confused" middle state to land in.
- Friendly name read via `PKEY_Device_FriendlyName` from the endpoint's
  property store (`IMMDevice::OpenPropertyStore`) — the same string
  Windows Sound settings shows.
- `AudioEndpointInfo` (`Audio/AudioAbstractions.cs`) gains `ContainerId`
  and `HardwareInstanceId` fields so `CoreAudioBackend` (the discovery
  source) can report both as raw metadata — the GUID-matching logic itself,
  including the genuine-vs-synthesized serial heuristic, belongs in Device
  Registry (which already owns persistence/keying, §3.1), not in the
  Watcher, same separation of concerns as everywhere else (§3.2/§3.3:
  Watchers report presence only, never decide identity/pairing).

## Decided (2026-09-13) — see src/Auris.Service/CLAUDE.md

All four open questions from this planning session are now ratified in the
component doc, not just here — this file stays as the implementation/
verification checklist, not the design record:

1. **Stable identity key** — §17 (full three-tier cascade, tie-break rule,
   genuine-vs-synthesized-serial heuristic). Also
   docs/clipboard/audio-endpoint-identity.md for the closed-questions
   summary.
2. **Discovery device-state scope** — §3.3 (Active only for the live
   signal; persisted entities survive absence per the pre-existing
   §6.1/§6.3/§6.6, unchanged).
3. **Live friendly-name tracking** — §3.3 (rides Audio Watcher's existing
   system-wide `OnPropertyValueChanged`, no new per-endpoint subscription)
   and §17.4.
4. **Echo-suppression refinement** — §3.14 (EventContext GUID threaded
   through as inert plumbing only; selective suppression itself deferred,
   blocked on a wire-protocol `Kind` field that doesn't exist).

## To verify (unknowns, not decisions)

- CsWin32 metadata coverage for the four COM interfaces above.
- Endpoint volume/mute control under the virtual service account
  `NT SERVICE\AurisService` (§10.7) — carried over from the existing open
  item, now finally testable with the Logitech headset.
- Whether the Logitech G635/G633s exposes a genuine USB `iSerialNumber`
  for its capture and/or render interface (tier 1), and if not, whether it
  exposes distinct Container IDs for the two (tier 2) — both relevant to
  decision 1.
- Whether `PKEY_Device_InstanceId` is actually retrievable from an audio
  endpoint's own property store via `IMMDevice::OpenPropertyStore`, or
  whether reaching the underlying PnP device node requires an additional
  SetupAPI walk (`CM_Get_Device_Interface_List` / `CM_Get_Parent` from the
  endpoint's Container ID) — implementation-critical for tier 1.
- Real latency of `SetMasterVolumeLevelScalar`/`GetMasterVolumeLevelScalar` —
  the current placeholder's doc comment assumes "in-process and fast," but
  the actual call is LRPC to the audio service process; confirm this
  doesn't need a dedicated-thread wrapper to honor §4.2's "no blocking I/O
  inside a mailbox" rule.
