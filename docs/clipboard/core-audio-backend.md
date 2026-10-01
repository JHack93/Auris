# Core Audio backend

**Implemented (2026-09-13)** — real endpoint discovery, volume/mute control and
change notifications, plus the GUID-keyed identity model of
src/Auris.Service/CLAUDE.md §17. Verified against the real devices of the
development machine under an interactive account; not yet under the service
account. Implementation notes live in src/Auris.Service/CLAUDE.md §15.2 (Core
Audio backend, hardware lineage, endpoint failure, bootstrap identity), the
provisional choices it made in §15.3. Identity (§17) was rebuilt on 2026-09-14
around the endpoint slot and non-editable facts only — see
docs/clipboard/audio-endpoint-identity.md.

**Test device** (covers both flows with one physical unit): **Logitech
G635 / G633s** gaming headset — exposes a capture endpoint (mic) and a
render endpoint (headphones/software surround).

See: src/Auris.Service/CLAUDE.md §3.3 (Audio Watcher), §3.5 (AudioLink), §3.14
(deferred echo-suppression refinement), §4.2 (no blocking I/O inside a
mailbox), §6.4 (activation asymmetry), §15 (implementation), §17 (audio
endpoint identity); docs/clipboard/audio-endpoint-identity.md (identity
sub-topic, resolved); docs/clipboard/winusb-backend.md (sibling backend).

## Scope

What "real" means for v1, matching root §2's "identical behavior regardless
of device type": master volume (scalar, 0.0–1.0) and mute, for one endpoint
at a time, Render and Capture alike. Explicitly out of scope: per-channel
volume, app/session-level volume (`ISimpleAudioVolume`), metering
(`IAudioMeterInformation`), and default-device-role tracking — association
is always to one fixed endpoint, never "whatever Windows currently calls
default."

## Implementation choices (as built)

- COM apartment: MTA, implicitly — every thread touching the COM objects is a
  thread-pool thread, which .NET initializes as MTA; no explicit
  `CoInitializeEx`, no STA/pump thread.
- One shared `IMMDeviceEnumerator`, created lazily and kept until the backend
  stops, backs discovery and per-endpoint activation.
- `IMMNotificationClient` registered before the enumeration pass; callbacks
  only enqueue. `OnDefaultDeviceChanged` is a no-op; `OnPropertyValueChanged`
  is filtered natively to `PKEY_Device_FriendlyName`.
- `IAudioEndpointVolumeCallback` registered per endpoint only while its
  `AudioLink` is active (§6.4).
- COM interop via CsWin32 — built-in (`[ComImport]`) COM, managed callback
  classes work as CCWs.
- COM faults on an opened endpoint → `AudioEndpointUnavailableException`; the
  pair suspends at once, and the backend re-verifies before reporting a real
  departure (CLAUDE.md §15.2 "Endpoint failure" — a refinement of the original
  "treat as departure" note, so a still-present endpoint is never marked absent
  forever).
- Friendly name from the endpoint property store; hardware lineage and
  Container ID from Configuration Manager (`CM_Locate_DevNode`,
  `CM_Get_Parent`, `CM_Get_DevNode_Property`).
- `AudioEndpointInfo` carries `HardwareInstanceId`/`ContainerId` raw; all
  identity judgment is Device Registry's.

## Verified (2026-09-13)

- [x] CsWin32 metadata covers `IMMDeviceEnumerator`, `IMMNotificationClient`,
      `IAudioEndpointVolume`, `IAudioEndpointVolumeCallback` (and
      `IPropertyStore`, `PROPVARIANT` helpers).
- [x] `PKEY_Device_InstanceId` from the endpoint property store names only the
      endpoint's `SWD\MMDEVAPI\…` software device; the serial needs a
      Configuration Manager parent walk (interface → device for composite USB).
- [x] Logitech G635/G633s: both endpoints under `USB\VID_046D&PID_0A89\00000000`
      — a placeholder serial shared by all units — with a real Container ID.
      Full per-device results in CLAUDE.md §17.3.
- [x] Sibling endpoints: every endpoint has a distinct slot via Device Topology
      (Realtek analog `\waveout2#65536` vs digital `\waveout5#65536`; G635
      `\global#65539` out vs `\global#65538` in). A rename in Sound settings
      changes only `PKEY_Device_DeviceDesc`; `PKEY_DeviceInterface_FriendlyName`
      holds the adapter half. Restart test on the real exe: all four sibling
      endpoints returned to their own IDs.
- [x] Latency: ~0.06 ms per `GetState` (two calls), ~0.5 ms per write, change
      callback ~2 ms after the write carrying our event-context GUID — no
      dedicated thread needed (§4.2).

## Still to verify

Done 2026-10-01: the live-hardware checklist ran on the real hardware and its
one finding (live arrivals losing the lineage, because the `SWD\MMDEVAPI` node
above does not exist yet at arrival) is fixed — Service CLAUDE.md §15.2,
"Hardware lineage". Record: `git show 7e623a4:docs/clipboard/audio-live-hardware-tests.md`.

- [ ] Endpoint volume/mute under `NT SERVICE\AurisService` (§10.7) — needs the
      install story.
- [ ] Live notifications with real hardware while the service runs:
      unplug/replug the headset (departure → `paired-audio-unavailable` →
      resume), disable/enable it in Sound settings, rename an endpoint there
      (re-report with the new `endpoint-name` + `AudioName`).
- [ ] Moving a serial-less USB device to another port (expected: `Model` tier
      replacement), and a driver update on the Realtek card (expected:
      `LocationByFormFactor`).
