# Audio live-hardware tests

Postponed by the user (2026-09-14), **run 2026-10-01** against the installed
0.4.0-beta.1 Service (Dev-Release, `NT SERVICE\AurisService`) with the real Pod
(firmware 0.4.1) paired to the Headset G635 microphone. Observed through a
JSON pipe session with `trace --all --level semantic` and the Service log.

See: src/Auris.Service/CLAUDE.md §3.3, §15.2 (Core Audio backend, endpoint
failure), §17 (identity tiers).

Checklist:
- [x] Unplug/replug the G635 while paired: departure → pair suspended,
      `paired-audio-unavailable` → same audio ID on return, pair operational,
      `AudioName` resent. **Matched by `AdapterName`, not `HardwareSerial`** —
      finding A below.
- [x] Disable/enable the endpoint in Sound settings: same as unplug, same
      finding A.
- [x] Rename while running (three renames, one a typo): same audio ID,
      `audio-changed` with the new `endpoint-name`, `AudioName` resent to the
      Pod within ~15 ms each time.
- [x] Move to another USB port (back panel only; no second controller
      available): pairing kept. The G635's placeholder serial `00000000` makes
      its instance ID port-independent, so after `re-enumerate` the hardware ID
      and Container ID are identical in the new port — `HardwareSerial` by the
      keys, not `Model` as this item expected for a serial-less device. The
      live re-arrival again matched only by `AdapterName` (finding A).
- [ ] Driver update/reinstall on the Realtek card — **declined by the user
      2026-10-01** (invasive; needs the Pod paired to that endpoint first).
      Expected `LocationByFormFactor` if slots were renumbered.
- [x] Endpoint volume/mute under `NT SERVICE\AurisService` — the whole run
      was on the installed Service, including device-side mute flips relayed
      to the Pod (the G635's worn boom bounces, each flip still delivered).

Side observations: a Pod unplug during the port hunt ended its read as
`ERROR_NO_SUCH_DEVICE` (433) again; every Pod/headset combination of
disconnects recovered without a restart.

## Finding A — live arrivals lose the hardware lineage

Every **live** endpoint arrival (USB replug, Sound-settings enable, port move,
and the monitor's own re-arrival) reported no `hardware-instance-id` and no
`container-id`, so §17's cascade could only use tier 5 (`AdapterName`). The
same endpoints read fully at bootstrap and on `re-enumerate --audio`, under the
same account — so it is timing, not permissions.

Cause (from the code, consistent with every case): `WindowsCoreAudioSystem
.ReadLineage` starts from the endpoint's own software device node
(`SWD\MMDEVAPI\{endpoint}`, `PKEY_Device_InstanceId`) via `CM_Locate_DevNode`.
Core Audio announces the endpoint before that node exists — a disable/enable
removes and recreates it even though the USB device never leaves — so the
locate fails and both values are null. The topology slot, read through
Device Topology, is present on the same arrivals.

Why it matters: today it worked, because one G635 has a unique adapter name.
Two identical headsets would be ambiguous at tier 5, the cascade refuses to
guess (§17.2), and the pairing would not come back until a Service restart or
`re-enumerate --audio`. Persisted snapshots keep their last known values, so
nothing is corrupted.

Options (not decided):
1. **Derive the lineage from the topology filter instead** (recommended to
   investigate first). `ReadTopologySlot` already reads the KS filter's
   interface path (`\\?\USB#VID_046D&PID_0A89&MI_..#…#{guid}\global`), and
   that interface belongs to the hardware function, which exists before the
   SWD node. Locate its device instance and walk up from there, falling back
   to today's path. No new event, no wait. Needs a probe to confirm the
   ancestor chain and Container ID come out identical to today's.
2. **Re-report when the SWD node appears**: a `CM_Register_Notification` for
   that device instance (or the audio endpoint interface class), re-reading
   the endpoint on arrival — event-driven, but a second notification path.
3. **A bounded one-shot re-read** shortly after an arrival with missing
   lineage — simplest, but a timer standing in for an event (root §4.1).
4. `CM_LOCATE_DEVNODE_PHANTOM` — unlikely: a node that does not exist yet is
   not a phantom either.
