# 23. Pod Firmware Update

Decided 2026-10-03; **built and hardware-confirmed the same day** (§23.8). The cross-cutting contract, including the user's flow, is [root §5.7](../root/05-interoperability.md); the Pod side, including why this shape beat the alternatives, is [pod §10](../pod/10-firmware-update.md); the Nexus side is [nexus §11](../nexus/11-updates.md), built the same day. The spike's loader client (branch `spike/pod-firmware-update`, commit `c6859d5`, `tools/debug/fw-update-bootsel/PicobootClient`) was the reference for the port.

## 23.1 The flow

1. Nexus hands Service a staged image path and a Pod serial. Service checks the image (§23.5) before touching the Pod, and refuses a serial it does not know as an Auris Pod (§23.4).
2. **Getting the Pod into the loader** — automatically when its firmware supports it, otherwise through the user (§23.4). Automatically: Service sends `EnterLoader` ([§16.1](16-pod-protocol.md), [root §5.7](../root/05-interoperability.md)); the Pod shows its *updating* screen, answers `EnterLoaderAck` once that frame is on the panel, and reboots into the loader. Both messages are pinned like the handshake ([§16.2](16-pod-protocol.md)) and have no payload; the Pod handles `EnterLoader` before its compatibility check, so it is obeyed at any `protocol_version`. Decided 2026-10-03 over a variant whose ack echoed a request token: one request per session, followed at once by a reboot, leaves no stale ack to tell apart. **The update state starts at the ack**: no ack means nothing changed, and the update fails cleanly — or falls back to the manual path.
3. Service finds that Pod's loader (§23.2), reads the slots to decide what to write (§23.3), writes under the rules of §23.3, verifies by read-back, and reboots with `FLASH_UPDATE` naming the slot it wrote.
4. The new image starts, confirms itself ([pod §10.5](../pod/10-firmware-update.md)) and handshakes as usual. If it never confirms, the boot ROM returns to the previous slot and the old firmware handshakes instead; Service sees the old `FirmwareVersion` ([§16.2](16-pod-protocol.md)) and reports the update as failed.

Measured: writing and verifying a full Auris image (95 sectors) takes ~7.5 s; with the reboots and the handshake the Pod is unusable for ~10–15 s. A verify failure, an interrupted transfer or a Service crash leaves the Pod in the loader, where it can be retried (§23.4, case "already in the loader").

## 23.2 Finding and driving the loader

- **Discovery, event-driven**: the loader declares its own WinUSB device-interface GUID, `{bc7398c1-73cd-4cb7-98b8-913a8fca7bf6}`, and Windows binds it with no driver install. Service registers for arrivals of that interface the way it already watches Pods ([§3.2](03-macro-architecture.md)) — no polling ([root §4.1](../../CLAUDE.md)).
- **Matching it to a Pod by serial**: the loader reports the Pod's own USB serial. Entered by the firmware (drive disabled), the loader is a single-interface device and the serial is in the interface path (`\\?\USB#VID_2E8A&PID_000F#<serial>#{…}`). **Entered by the button**, its drive is enabled, the device is composite, the PICOBOOT interface path carries `&MI_01` and an instance id instead — the serial is on the **parent** device, one `CM_Get_Parent` away.
- **Hiding the drive of a button-entered loader**: once such a loader is matched to a known Pod, Service's first act is `REBOOT2` with type `BOOTSEL` and the flag that disables the mass-storage drive (`p0` = `0x01`, the same one the firmware uses) — so the user has nothing to copy files onto or click by mistake during the update. The loader re-enumerates in about a second without a drive, as a single-interface device with the serial in its path, and from then on both entry paths look identical. The drive is visible for that second or two, and Windows may flash an AutoPlay or Explorer window; that cannot be prevented. **Hardware-confirmed 2026-10-03**: a loader entered by holding BOOT while plugging in arrived with its drive at 18:09:51 and came back without it, single-interface, at 18:09:52; the update then ran to the end by itself.
- **Protocol**: PICOBOOT over plain WinUSB through P/Invoke, no libusb, no picotool — a 32-byte command (magic `0x431fd10b`, token, command id) on the bulk OUT pipe, data in the command's direction, then a zero-length ack the other way; an error stalls the endpoint and the `IF_RESET` vendor request clears it. Commands used: `EXCLUSIVE_ACCESS`, `EXIT_XIP`, `FLASH_ERASE`, `WRITE`, `READ`, `REBOOT2`, and `GET_INFO` with `SYS_INFO_BOOT_INFO` for the partition booted last (pico-sdk `boot/picoboot.h`; the reply is a word count, the flags answered, then `boot_info_t`, whose third byte is that partition — read back as picotool reads it, on hardware). `REBOOT2` with type `FLASH_UPDATE` (`0x4`) and `p0` = the slot's XIP address is accepted over PICOBOOT.
- **The loader enforces nothing** about where it writes: slot, settings region, partition table, all reachable. Every rule in §23.3 is Service's to enforce.

## 23.3 What to write, and the writer rules

**Reading the flash decides it — the Pod is not asked.** That works for every case, including a Pod that cannot report anything (legacy, already in the loader):

- **No partition table at `0x0`** → the single-image layout: write the partition table (8 KB at `0x0`, carried by Service as a fixed resource — the layout is a contract, [pod §9.3](../pod/09-runtime-tunables.md)), then the image into slot A. This is the one-time migration ([pod §10.4](../pod/10-firmware-update.md)).
- **Partition table present** → work out which slot is safe to overwrite. **Corrected 2026-10-03**: this said confirming an image erases the other slot, so the empty slot is the inactive one. The ROM erases the other slot only when the new image is a version downgrade, and six confirms on a real Pod all left both slots holding an image ([pod §10.5](../pod/10-firmware-update.md)). In order:
  1. **A slot whose image is unconfirmed** (still flagged TBYB in its `IMAGE_DEF`) is the inactive one, whatever booted last. This catches a Pod that entered the loader straight from a trial image: the last-booted slot is then the trial slot, and the only good image is in the *other* one.
  2. Otherwise **an empty slot** (no `IMAGE_DEF` in its first sector): the other one is the running image, or there is none — slot A when both are empty.
  3. Otherwise, both holding a confirmed image, **the slot that did not boot last.** The loader reports the last-booted partition in its boot info (picotool reads it as "last booted partition"), so Service asks for it rather than infer it from flash content. When the loader cannot say, the update is refused rather than guessed.

  On the Pod both cases happen: of four confirmed updates through Service, one erased the other slot and the rest did not, and a same-version trial confirmed through picotool erased it too (2026-10-10), so rule 3 is the normal case, not the exception. Anything at `0x0` that is neither an image, erased flash nor this exact partition table is refused.

Writer rules, for every slot write:

- **Never the running slot** — that would remove the fallback. The rule above guarantees it.
- **Take only `rp2350-arm-s` UF2 blocks.** pico-sdk 2.x adds an `absolute`-family block at `0x10FFFF00`, inside the Pod's settings region; writing it would erase the journal's last sector. Refuse any image larger than one slot (2040 KB, [pod §10.4](../pod/10-firmware-update.md)) or reaching past it.
- **Erase the slot's first sector first and write it last.** It holds the image's `IMAGE_DEF`; with it written last, an interruption anywhere leaves no bootable image in the slot, and the boot ROM comes up in the loader. Written front to back, a half image was started by the boot ROM and the Pod needed the button ([pod §10.4](../pod/10-firmware-update.md)).
- **Never write the settings or blob regions**, and erase only the sectors written — never a whole-chip erase.
- **Verify by read-back before the reboot**; on a mismatch stay in the loader and report.
- The image is linked at `0x10000000` whichever slot it goes to; only the write addresses move.

## 23.4 Getting the Pod into the loader: automatic, or through the user

Service decides from what it knows of the Pod:

| The Pod | How it gets into the loader |
|---|---|
| Connected, firmware at or above the first version with the command | Automatically (§23.1 step 2) |
| Connected, firmware below that version (legacy, up to 0.5.0) | Through the user |
| Connected, has the command but sends no ack within a short timeout | Through the user (fallback) |
| Known but not connected (its image never starts) | Through the user, started from Nexus |
| Already in the loader with a known serial and an Auris image (a failed update, or the button pressed) | Nothing to do — continue at step 3; Nexus offers "update / retry" |
| Incompatible session (protocol too old) | Automatically: the command is accepted at any `protocol_version` ([root §5.7](../root/05-interoperability.md)) |

"The first version with the command" is a constant in Service, so a legacy Pod is recognised from its `FirmwareVersion` ([§16.2](16-pod-protocol.md)) without sending a command and waiting for a timeout.

**Through the user**: Service enters a *waiting for the loader* state for that Pod and pushes it to Nexus, which shows the instructions (BOOT + RESET, or hold BOOT while replugging) and a Cancel. Service then waits for a loader arrival (§23.2) **with that Pod's serial**, restarts it without its drive (§23.2), and carries on at step 3 by itself. In this state the Pod's departure as an Auris device is the expected first half of the step, not a disconnect. The wait ends on Cancel, or on a timeout of a few minutes — the update belongs to Service, so closing Nexus does not cancel it, but nobody would see the prompt — returning to the normal state with nothing changed.

**A loader with a serial Service does not know as an Auris Pod is never touched** outside a Pod-setup detection session the user started ([root §5.8](../root/05-interoperability.md), `Orchestration/PodSetupManager.cs`): it may be someone's unrelated RP2350 board in BOOTSEL. Inside one it is only read, and written only after the user picks it; that setup erases the whole flash, so it runs through its own eraser (`Firmware/FactoryEraser.cs`), never by relaxing the rules of §23.3; the install after it is `SlotWriter`'s, onto slot A with the partition table. **Hardware-confirmed 2026-10-07** on a Pod: a blank board in 47 s (erase 37 s, all read, nothing to erase), a reinstall from a running Pod in 54 s (6 s more erase), and an unplug 10 s into the erase and 3 s into the write each failed cleanly, came back in the loader by itself on replug without BOOT, and set up on the retry. Only `USB\VID_2E8A&PID_000F` is a loader at all (`LoaderSerial`); any other device on the PICOBOOT interface class is logged at Information with its instance ID and ignored. The known serials are the Pods already in `state.json` ([§3.7](03-macro-architecture.md)). A loader for a known Pod that arrives with no update in progress is reported to Nexus, which offers to update it.

**Since 2026-10-08** ([root §5.8](../root/05-interoperability.md)): such a loader is first read for an Auris image (either slot, through the same binary info as §23.5). With one, the Pod shows *in its loader* as above; with none, the Pod stays *disconnected* and the loader is left alone — an erased board is no longer that Pod, and may be another device. Only a known serial is read, so the rule above still holds. An update that took the Pod into its loader itself needs no read. Reading stays small: each slot's first sector, then targeted reads where the binary-info entries point — never a whole slot (~4.6 s each at the loader's 2.3 s/MB). **On the Pod, 2026-10-08**: the image needs 5 page reads after the first 4 KB (replayed on its bytes as read from the slot), and the loader's arrival and its report in the same logged second, with the drive on or off. A Pod entered by `enter-loader` showed `in-loader` (current image, and a pre-USB-ID image by name alone); the same board with both slots' first sectors erased stayed `disconnected` and was listed as a plain board; forgotten while in its loader, it was listed as an Auris Pod with its version; and a connected Pod forgotten stayed listed until `drop-pod`, then registered again on `re-enumerate`.

**The same read gives the image's build type** (2026-10-09, [root §5.7](../root/05-interoperability.md)): one more binary-info entry, `PicobinImage.BinaryInfo.BuildType`, Release when the image declares none. A saved Pod in its loader takes it as its `BuildType`, so an update offered while it waits there keeps the build it holds; a Pod Creator candidate carries it as `PodCandidate.BuildType`.

Accepted limit, not worked around: a legacy Pod's first update needs the user's hands once and shows no updating screen.

## 23.5 Checking the staged image

Service does not trust the file Nexus staged, even though Nexus has verified the published hash: before the Pod is touched, the UF2 must contain `rp2350-arm-s` blocks only within one slot (§23.3), be a TBYB image, and carry the version Nexus said it is (the version embedded in the image's metadata, compared with the request). A failure is reported and the Pod is left alone.

As built (`Firmware/FirmwareImage.cs`, `PicobinImage.cs`, moved with `PodFlashLayout.cs` to `src/Auris.Contracts/Firmware/` on 2026-10-03 so Auris Nexus reads a local file's version with the same parser, [nexus §11](../nexus/11-updates.md)): the blocks must also be contiguous from `0x10000000`, which every real UF2 is. The version is the program version string the Pod build declares as binary info (`pico_set_program_version`, from `pod_version.h`). Its header sits at `0x124` in Auris's build, past the first 256 bytes where pico-sdk's own comment says to look, so the parser searches the image's first 4 KB and requires both of the header's markers. A bad image is refused by `update-firmware` itself, before any update starts.

## 23.6 State while updating

The Pod disappears as an Auris device for the duration, and the loader arrives in its place. Neither may surface as a disconnect. Two new Pod states ([§6.2](06-entity-lifecycle.md)): *waiting for the loader* (§23.4) and *updating* — from the Pod's ack, or from the loader's arrival on the manual path, until the new image handshakes or the update fails. The paired AudioLink is suspended as for any Pod that is not live. Each wait of an update has its own timeout (Dev-Release tunables, [§3.8.1](03-macro-architecture.md)): the ack (2 s), the user (5 min), and the restart (30 s, which also bounds the loader appearing after an ack). The write itself is bounded by WinUSB's 10 s pipe timeout per transfer. A Pod with an update running, or a known Pod in its loader, is kept in the registry while absent even with nothing saved, so it is never announced as removed half way ([§6.2](06-entity-lifecycle.md)).

## 23.7 Notes

"Known Pod" (§23.4) is implemented as a Pod in the registry: saved in `state.json`, or present this session. A loader of a Pod seen only this session and then pruned is ignored like an unknown one. Once every Pod is saved at its first handshake ([§6.1](06-entity-lifecycle.md)), that second case goes away.

## 23.8 Implementation (built 2026-10-03)

Decided with the user before building: the pipe contract, the version check through binary info, three Dev-Release timeouts, and the staging folder left to Setup.

- **Contract** (`Auris.Contracts`):
  - `update-firmware --serial S --path P --version X.Y.Z` and `cancel-firmware-update --serial S` ([§15.4](15-implementation.md));
  - the `firmware-update-changed` event, carrying a `FirmwareUpdateInfo` (phase, version, percent, error);
  - `list-firmware-updates` (added 2026-10-08), its pull-side counterpart: each running update's last report, so a client that reconnects mid-update shows its progress at once rather than at the next push. A finished one is not listed — the Pod's status and firmware version already say how it ended;
  - three new `PodStatus` values ([§6.2](06-entity-lifecycle.md)).
- **Pure logic, unit-tested against a fake loader holding a full 16 MB flash** whose programming ANDs bits as real NOR does (`tests/Auris.Service.Tests/Firmware/`):
  - `FirmwareImage` (§23.5);
  - `SlotPlanner` (§23.3 rules);
  - `SlotWriter` (writer rules, plus a guard refusing any erase or write outside the image area below `0x800000`). On the single-image layout it writes the partition table **first**, before anything in slot A, so the old image loses its `IMAGE_DEF` before its body is touched;
  - `FirmwareUpdateRun` (the whole update as a state machine, signalled by the Orchestrator, reporting through the mailbox).
- **Native**:
  - `PicobootDevice` (overlapped WinUSB, one command at a time; `IF_RESET` after an error);
  - `LoaderWatcher` (a `CmDeviceInterfaceMonitor` on the loader's GUID; never opens a loader);
  - `LoaderDeviceResolver` (serial from the instance IDs, through the parent for a composite loader).
- **Orchestration**:
  - `FirmwareUpdateManager`, Orchestrator-thread only like Pairing Manager;
  - `PodEntry.UpdatePhase` and `InLoader`;
  - `PodLink.TrySendEnterLoader`, sent at any protocol version once a Handshake arrived;
  - the ack reported as `PodLoaderAcknowledged`;
  - an incompatible Pod's firmware version read from the pinned Handshake bytes, which is how a legacy Pod is told apart. It was dropped before.
- **The partition table** is `Firmware/pod-partition-table.bin`, an embedded copy of the `pt.bin` the Pod build emits. Refresh it when `src/Auris.Pod/pt.json` changes.
- **Dev-Release diagnostics** ([§15.4](15-implementation.md)): `enter-loader` and `inspect-loader`.
- **The image check** (2026-10-08, §23.4): `Firmware/PodImageProbe` reads each slot's first 4 KB, then one 256-byte page per binary-info pointer it still needs, through `PartialImage` and `PicobinImage.ScanBinaryInfo` in `Auris.Contracts` — the same scan that reads a staged file's version (§23.5). `Orchestration/LoaderInspector` reads each board once per arrival (flash size and image) for both a known Pod's entry and Pod setup's candidates, because WinUSB opens a loader for one caller at a time; a new search, or an update ending with the Pod still in its loader, reads it again.

**Hardware, 2026-10-03, against the Pod with firmware 0.6.0 and a development Service**, each update through the pipe:
1. By command plus the one-time migration from the single-image layout (partition table, then slot A): ack within 0.4 s, done in ~9 s.
2. Into slot B, because it was empty.
3. Into slot A, because it was empty: the ROM had erased it this time.
4. From `in-loader` (`enter-loader`, then the update with no command needed), into slot B because "slot A booted last". `inspect-loader`'s boot info matched picotool's.
5. Through the user: started while the Pod was unplugged (`waiting-for-loader`), BOOT held while plugging in, the drive hidden in a second, done by itself.

Every one came back as 0.6.0, paired, and reported `done`. Two bugs the unit tests had not caught were found this way: the binary-info header position (§23.5), and the reply's first phase for a Pod already in its loader.
