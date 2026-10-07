Pod setup (factory-new board → Auris Pod) — plan, awaiting go-ahead
Belongs to: root §5.7, §9; service §23; nexus §11; pod §10.

## Decided with the user (2026-10-06)

- Form: a "Set up a new Pod" flow in Auris Nexus, carried out by Auris Service. Every release.
- Detection mode, like Bluetooth "add device": Service ignores unknown loaders except during a session the user started. One enumeration pass at start, then the existing loader watcher's arrivals/departures. One session at a time, owned by the Nexus pipe connection that started it. The session is a lock held from opening the dialog until closing it (or the connection dropping), independent of detection, which is only the candidate window (2026-10-07).
- Detection timeout belongs to Service (Dev-Release tunable, 2 min; the erase block size is one too); Service pushes an event when it fires. Nexus may stop detection earlier.
- Timeout does not abort the procedure: the list stays, departures still remove candidates (the watcher runs anyway), no new candidates are added. The user can pick a listed device (Service re-checks it is still present), restart detection, or close the dialog (cancels the intent, ends the session).
- Allowlist: VID/PID `2E8A:000F` only (RP2350 boot ROM; changes only through OTP white-labelling, not seen on our board). Rejected `2E8A` loaders seen during detection are logged with VID/PID. No deep search.
- Read-only checks during detection: flash size ≥ 16 MB, chip info via `GET_INFO`. A device held by another program is listed as "in use".
- Known Pods are hidden unless the user turns on a "show existing Pods" filter; names differ ("RP2350" vs "Auris Pod"); the confirmation text differs for a reinstall.
- Setup = erase to factory, then install, even on an existing Pod. `state.json` is untouched (pairing applies again; Forget is the separate control).
- Adopting the picked serial needs no `state.json` entry: permission for that serial lasts for the setup only; the board registers normally on its first handshake.
- A/B layout written directly. Version: latest in the channel by default; older ones down to 0.6.0 (first A/B) only on demand.
- Channel: option (a) — same rule as updates, a Dev-Release Nexus offers dev firmware only, a normal one normal only.
- No tunables are delivered to the Pod today, so no Pod settings come back after a reset.

## Factory write order

1. Erase partition table's and slot A's first sectors (nothing bootable from here on).
2. Erase the rest of the 16 MB, in blocks within WinUSB's 10 s transfer timeout.
3. Write the partition table.
4. Write slot A, first sector last.
5. Verify by read-back. 6. Reboot. Any interruption → no bootable image → loader by itself → retry.

## Work

1. Contract — approved 2026-10-07, written in root §5.8; DTOs and event name in `Auris.Contracts` done (`PodDetectionState`, `PodCandidate`, `PodDetectionInfo`, `FirmwareUpdatePhase.Erasing`, `pod-detection-changed`). Commands are Service-side (`CommandRouter`).
2. Service: `PodDetectionSession` (Orchestrator thread); VID/PID check + rejected log in `LoaderWatcher`/`LoaderDeviceResolver`; flash/chip `GET_INFO` in `PicobootDevice`; a separate factory writer (the update path's `SlotWriter` guards stay untouched); setup mode in `FirmwareUpdateRun`. Tests on the fake 16 MB loader: write order, interruption at each step, filtering, timeout/stop/pipe close, `setup-pod` refused outside the session or for a departed/unlisted serial.
3. Nexus: `FirmwareCatalog` lists all releases ≥ 0.6.0 in the channel; Pods-page button and dialog (detection, cards, filter, restart/cancel, version picker, confirmation, progress, result); strings per the language-pack contract (setup §10.1 — check whether a bump is needed).
4. Docs: root §4.1 (enumeration-on-detection exception), §5.7, §9 (remove item, add the dev-Pod-on-normal-install item); service §23.3/§23.4/§23.8; nexus §11; changelog.

## Hardware verification

1. Read flash size and chip info through the loader; time a full erase in blocks. Seen 2026-10-07 with picotool on the Pod: `GET_INFO` flash devinfo `0x0c00` (CS0 size field 12 → 16 MB), chip ID 64-bit; still to read from Service and to time the erase.
2. Wipe the Pod with picotool (user's go-ahead then); detect as "RP2350"; set up from a release; handshake, pairing kept.
3. Reinstall onto it as an existing Pod.
4. Unplug during erase and during write; back in the loader, retry succeeds.
5. Unrelated RP2350 boards: unit tests only.

Commits: `feat(service)`, `feat(nexus)`, `docs`.
