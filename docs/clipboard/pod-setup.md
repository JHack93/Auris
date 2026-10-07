Pod setup (factory-new board → Auris Pod) — plan, awaiting go-ahead
Belongs to: root §5.7, §9; service §23; nexus §11; pod §10.

## Decided with the user (2026-10-06)

- Form: a "Set up a new Pod" flow in Auris Nexus, carried out by Auris Service. Every release.
- Detection mode, like Bluetooth "add device": Service ignores unknown loaders except during a session the user started. One enumeration pass at start, then the existing loader watcher's arrivals/departures. One session at a time, owned by the Nexus pipe connection that started it. The session is a lock held from opening the dialog until it is closed, the connection drops, or a setup ends (Nexus then shows the result and returns to its page), independent of detection, which is only the candidate window (2026-10-07).
- Detection timeout belongs to Service (Dev-Release tunable, 2 min; the erase block size is one too); Service pushes an event when it fires. Nexus may stop detection earlier.
- Timeout does not abort the procedure: the list stays, departures still remove candidates (the watcher runs anyway), no new candidates are added. The user can pick a listed device (Service re-checks it is still present), restart detection, or close the dialog (cancels the intent, ends the session).
- Allowlist: VID/PID `2E8A:000F` only (RP2350 boot ROM; changes only through OTP white-labelling, not seen on our board). Rejected `2E8A` loaders seen during detection are logged with VID/PID. No deep search.
- Read-only checks during detection: flash size ≥ 16 MB via `GET_INFO` (no chip ID: the serial is the chip ID, dropped 2026-10-07). A device held by another program is listed as "in use".
- Known Pods are hidden unless the user turns on a "show existing Pods" filter; names differ ("RP2350" vs "Auris Pod"); the confirmation text differs for a reinstall.
- Setup = erase to factory, then install, even on an existing Pod. `state.json` is untouched (pairing applies again; Forget is the separate control).
- Adopting the picked serial needs no `state.json` entry: permission for that serial lasts for the setup only; the board registers normally on its first handshake.
- A/B layout written directly. Version: latest in the channel by default; older ones down to 0.6.0 (first A/B) only on demand.
- Channel: option (a) — same rule as updates, a Dev-Release Nexus offers dev firmware only, a normal one normal only.
- No tunables are delivered to the Pod today, so no Pod settings come back after a reset.

## Factory write order

1. Erase partition table's and slot A's first sectors (nothing bootable from here on).
2. Erase the rest of the 16 MB in 256 KB blocks (tunable): read each block, erase only its non-blank sectors (decided 2026-10-07).
3. Write the partition table.
4. Write slot A, first sector last.
5. Verify by read-back. 6. Reboot. Any interruption → no bootable image → loader by itself → retry.

## Work

1. Contract — approved 2026-10-07, written in root §5.8; DTOs and event name in `Auris.Contracts` done (`PodDetectionState`, `PodCandidate`, `PodDetectionInfo`, `FirmwareUpdatePhase.Erasing`, `pod-detection-changed`). Commands are Service-side (`CommandRouter`).
2. Service — done 2026-10-07: `PodSetupManager` (session lock + detection window), `FactoryEraser`, setup mode in `FirmwareUpdateRun`, `GetChipInfoAsync`, rejected-loader log, owner-only events (`IEventBroadcaster.SendTo`), `PipeClientDisconnected` from `UiPipeRegistry`, two tunables; tests: `FactoryEraserTests`, `PicobootDeviceTests`, setup cases in `FirmwareUpdateRunTests`, `PodSetupFlowTests`. Docs: root §5.8, service §3.8.1, §15.4, §15.6, §23.4.
3. Nexus: `FirmwareCatalog` lists all releases ≥ 0.6.0 in the channel; Pods-page button and dialog (detection, cards, filter, restart/cancel, version picker, confirmation, progress, result); strings per the language-pack contract (setup §10.1 — check whether a bump is needed).
4. Docs: root §4.1 (enumeration-on-detection exception), §5.7, §9 (remove item, add the dev-Pod-on-normal-install item); service §23.3/§23.4/§23.8; nexus §11; changelog.

## Hardware verification

1. Done 2026-10-07 on the Pod (serial = chip ID `716F4DA814D79F65`): Service's `GetChipInfoAsync` reads 16 MB (flash devinfo `0x0c00`). Erase through the loader runs ~12 s/MB (~45 ms per 4 KB sector, the ROM erases sector by sector): 256 KB blocks take ~3 s; a 1 MB block exceeded WinUSB's 10 s timeout (`ERROR_SEM_TIMEOUT`), after which the loader answered normally again. Full 16 MB erase ≈ 190 s. Reading 16 MB in 256 KB chunks ≈ 37 s. The Pod was left fully erased, in BOOTSEL.
2. Done 2026-10-07: the Pod, wiped by the erase timing, set up from a local 0.6.0 build through a dev Service: detected (known Pod in the dev state), erase 37 s (read only, all blank), write+verify 9.6 s, handshake 0.6.0 at 47.3 s, pairing kept, lock released on stop.
3. Done 2026-10-07: reinstall from the running Pod (`enter-loader`, dev): erase 43 s (6 s erasing used sectors), write+verify 10 s, done at 54 s, pairing kept; the setup's end released the lock at once.
4. Done 2026-10-07: unplugged 10 s into the erase and 3 s into the write — each time `failed` with `ERROR_GEN_FAILURE`, lock released, and on replug without BOOT the board came up in its loader by itself; each retry succeeded (done at 47 s and 50 s, paired).
5. Unrelated RP2350 boards: unit tests only.

Commits: `feat(service)`, `feat(nexus)`, `docs`.
