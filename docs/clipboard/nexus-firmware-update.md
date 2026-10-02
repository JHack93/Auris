# Nexus-driven Pod firmware update — brainstorm notes

Parked (`src/Auris.Nexus/CLAUDE.md` §11) until Auris Pod firmware exists — this is scratch material for whoever
picks the flow up, not a spec.

Two things are already settled and don't need re-litigating:

- Nexus → Service → Pod only, never Nexus → Pod directly (root CLAUDE.md §5.1 — Nexus never touches USB/hardware,
  full stop, no exception for this).
- Nexus hands Service a file **path**, not a streamed blob over the pipe. Implies a shared staging folder under
  `%ProgramData%\Auris` with the ACL mirrored from `logs\` (`src/Auris.Service/CLAUDE.md` §10.5): write open to
  interactive users, read restricted to the service account — the opposite direction from `state.json`/
  `settings.json`, same idea as `logs\` just flipped which side writes.

Everything else, genuinely open:

- **Pod-side state.** The Pod is presumably unusable while flashing — needs a state distinct from the existing
  §6.2 table (`Flashing`? `Updating`?). Does the paired AudioLink side suspend too, same as any other "Pod not
  live" case? Probably yes, not confirmed.
- **Boot-button question.** If the RP2350 needs physical intervention (its own bootloader entry) to accept new
  firmware, that caps what "flash from Nexus" can mean regardless of how nice the software side is. Needs an
  answer from the firmware/hardware side (see the RP2350 reference material and whatever the firmware branch
  settles on for bring-up) before this can be designed for real.
- **Transfer path once flashing starts.** Root §5.3 reserves the Bulk data channel for exactly this, not yet
  implemented. Service reads the staged file and streams it to the Pod — over that channel, presumably, but the
  actual framing/chunking/ack scheme is undesigned.
- **Command syntax.** Something like `flash-pod --serial S --file <path>` — exact shape, whether it's privileged,
  and how progress is reported back to Nexus (a new event? polling `pair-status`-style, which would violate the
  no-polling default, root §4.1 — probably wants a progress *event* stream instead) are all open.
- **Where the file comes from.** The idea floated: Nexus can check a repo for available firmware, download it, and
  place it in the staging folder itself, then tell Service which file to use for which Pod. That's a Nexus-side
  concern (network access, versioning, trust of the downloaded binary) layered on top of the staging-folder
  mechanism above — needs its own design pass (signature/integrity check on the downloaded firmware before Service
  ever reads it, at minimum).
- **Atomicity/failure handling.** What happens if the Pod disconnects mid-flash, or the file turns out to be
  corrupt/wrong — does the Pod brick, recover to its previous firmware, or need the boot-button path regardless?
  Depends entirely on what the RP2350/TinyUSB bootloader actually supports.

## Feasibility desk check (2026-10-02, branch `spike/pod-firmware-update`)

Sources: pico-sdk 2.3.1's boot ROM headers (`boot/bootrom_constants.h`, `boot/picoboot*.h`, `pico/bootrom.h`,
`pico_crt0/embedded_start_block.inc.S`, `tools/CMakeLists.txt`) and the Pod's own flash map (Pod §9.3,
`src/storage/flash_layout.h`). The RP2350 datasheet in `<reference folder>` was not reachable from the machine
this ran on; everything below is **to be confirmed on hardware** by the spikes at the end.

**The boot-button question is answered: no physical intervention is needed.** Firmware can reboot itself into
the boot ROM's USB loader with `rom_reboot(REBOOT2_FLAG_REBOOT_TYPE_BOOTSEL, …)` (or `reset_usb_boot`), and BOOTSEL
can be entered with its mass-storage drive disabled (`p0` flag `0x01`) so only the PICOBOOT interface appears.
The physical button stays the last-resort recovery, as today. Three ways to deliver an image follow from that.

**A — reboot into BOOTSEL, Service writes the image over PICOBOOT.** The Pod, on a command from Service, reboots
into the boot ROM; it re-enumerates as the RP2350 loader (Raspberry Pi VID, a different PID), not as Auris. Service
then speaks PICOBOOT to it (`PC_EXCLUSIVE_ACCESS`, `PC_FLASH_ERASE`, `PC_WRITE`, `PC_REBOOT2` — `picoboot.h`), the
same protocol picotool uses, and reboots it into the new image.
- For: cannot brick — the loader is in ROM, so a failed transfer just leaves the Pod in BOOTSEL, retryable. No
  firmware-side update code, no Bulk channel, no flash-map change; works on every Pod already in the field.
- Against: Service must discover and drive a *second* USB device type (to check: whether the PICOBOOT interface
  binds WinUSB on its own via MS OS descriptors, which would keep §2's no-driver-install rule). While it runs the
  Pod is not an Auris device, so pairing state sees a disconnect; the update must be bracketed so that is not
  surfaced as one. If the new image is bad (boots, then fails), there is no automatic fallback: recovery is a
  re-run from BOOTSEL — reachable only by the button if the bad image never gets as far as accepting the command.
- Must preserve the settings region (`0xFF0000`): erase only the image's sectors, never a full-chip erase.

**B — A/B partitions with try-before-you-buy, image streamed over the Bulk channel.** The boot ROM supports a
partition table (`pico_embed_pt_in_binary`), A/B slot selection (`rom_pick_ab_partition`, `rom_get_b_partition`),
partition-checked writes (`rom_flash_op`), and TBYB images (`PICO_CRT0_IMAGE_TYPE_TBYB`): after
`rom_reboot(REBOOT2_FLAG_REBOOT_TYPE_FLASH_UPDATE, …, p0 = slot base)` the new image is tried once and must call
`rom_explicit_buy` to keep it; otherwise the next boot falls back to the old slot.
- For: the Pod stays an Auris device until the final reboot; an image that boots but misbehaves is rolled back
  automatically; the update is the Bulk channel's designed use (root §5.3).
- Against: needs the Bulk channel and its pause protocol built on both sides, plus firmware that writes its own
  inactive slot. Writing is ~54 ms of whole-device freeze per sector (Pod §9.3): today's ~375 KB image is ~92
  sectors, so ~5 s of non-interactive UI, and never during enumeration (Pod §9.4). And it changes the flash map:
  the image moves from a bare binary at `0x0` into partition slots, which **every deployed Pod needs once by
  hand** (a BOOTSEL flash of a UF2 carrying the partition table).
- The flash map has room without moving anything that is a contract: two slots of up to 2 MB fit inside the
  existing 0–4 MB image budget (image is ~375 KB today, 8%), the settings region at `0xFF0000` stays outside every
  partition, and the reserved blob region is left alone. The earlier worry that A/B collides with storage is
  unfounded; what changes is only the image-budget check.

**C — A as transport, B's partitions for safety.** Service writes the *inactive* slot over PICOBOOT and reboots
with `FLASH_UPDATE`, so TBYB still guards against a bad image, without building the Bulk path. Same one-time manual
re-flash as B.

**Spikes to run next** (one `tools/debug/` brick each, README with pass/fail):
1. `fw-update-bootsel`: a command that reboots into BOOTSEL with MSD disabled; check what Windows enumerates and
   whether it binds WinUSB without a driver install; write and verify an image with picotool, then from a minimal
   C# PICOBOOT client; confirm the settings region survives.
2. `fw-update-tbyb`: a partitioned build (two slots inside 0–4 MB), a TBYB image that buys itself only on a
   condition; confirm fallback when it does not, and that settings survive the transition from today's layout.
3. Only if B is preferred: firmware writing its own inactive slot (via `rom_flash_op`), timing a full image.

### Spike 1 results — `fw-update-bootsel` (2026-10-02, work PC, real Pod)

- **Self-entry into the loader works**, no button: `rom_reset_usb_boot(0, 0x01)` brought the Pod up as
  `USB\VID_2E8A&PID_000F`, "RP2350 Boot", status OK, **bound to `WINUSB` by Windows itself** — no prompt, no Zadig,
  **no drive letter** (MSD disabled as asked). Option A keeps root §2's no-driver-install rule.
- **picotool talks to it without any driver work** (`picotool info -a` read the brick's metadata).
- **`picotool load -v -x` wrote and verified the 750 KB Auris UF2 in 7.1 s**, then started it; the Pod came back as
  `USB\VID_1209&PID_4155` (WinUSB) by itself.
- **Same USB serial in both modes** (`716F4DA814D79F65`, the chip's unique ID): the loader instance and the Auris
  instance carry one serial, so Service can tell *which* Pod is sitting in the loader — this matters for multi-Pod
  (root §4.5) and for bracketing the update so it is not reported as a disconnect.
- **Settings survive**: Language and Brightness changed before the round were still set afterwards (user, on the Pod) — `picotool load` erases only the sectors it writes, so the region at `0xFF0000` is untouched.
- Not yet done: the C# PICOBOOT client round.

### Spike 1, round 2 — the C# PICOBOOT client (2026-10-02, work PC, real Pod)

- `tools/debug/fw-update-bootsel/PicobootClient`: plain WinUSB through P/Invoke, no libusb, no picotool. It finds the
  loader by the boot ROM's own interface GUID `{bc7398c1-73cd-4cb7-98b8-913a8fca7bf6}`; the device path carries the
  Pod's serial (`\?\USB#VID_2E8A&PID_000F#<serial>#{…}`), so Service can pick the right Pod from the path alone.
- **Passed**: 92 sectors erased and written in 6.0 s, all read back equal (6.9 s total), `PC_REBOOT2` back into the
  new image; the Pod returned as Auris with the same serial, touch working, Language and Brightness kept (user).
- **Must-know for any implementation**: a pico-sdk 2.x UF2 carries one extra "absolute"-family block
  (`0xe48bff57`) at `0x10FFFF00` — inside the Pod's settings region. A writer must take only the `rp2350-arm-s`
  (`0xe48bff59`) blocks and refuse anything past the 4 MB image budget; the client does both.
- **Option A is confirmed end to end.** Next: spike 2, `fw-update-tbyb` (options B/C).
