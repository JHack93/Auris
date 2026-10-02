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

### Spike 2 results — `fw-update-tbyb` (2026-10-02, home PC, real Pod)

Partition table from `tools/debug/fw-update-tbyb/pt.json` (A `0x2000–0x200000`, B `0x200000–0x3FE000`), written with
picotool; every image then written by the round-2 C# client, extended with `--slot` and `--update`
(`PC_REBOOT2` with `FLASH_UPDATE`, `p0` = the slot's XIP address — the boot ROM accepts it over PICOBOOT).

- **Unbought TBYB image gets exactly one try.** `NEW` in B booted with `buy_pending=1`; a plain reboot went back to
  `OLD` in A.
- **Bought image is kept**: `explicit_buy` → 0, `NEW` stays in B across reboots. **Buying erases the other slot**
  (flag `0x04`, `OTHER_ERASED`; slot A read back all `0xFF`). So after a successful update there is no previous
  image to return to — the fallback protects only the window before the buy, which is the one that matters.
- **An image that hangs falls back with no button**: reset after ~17 s (the boot ROM's TBYB watchdog), back on the
  bought slot. With the image starting its own watchdog first (as Auris does), the fallback came after that
  watchdog's 2 s instead — the fallback holds either way, since an unbought TBYB image is never chosen on a normal boot.
- **Blocker for B/C as Auris stands: an XIP pointer to the settings region faults from a slot.** The boot ROM's
  address translation maps only the booted slot, so `XIP_BASE + 0xFF0000` is not the settings region any more. The
  brick's raw flash read (`flash_do_cmd`, `0x03`) returned the settings record fine; its XIP read hard-faulted.
  **Real Auris loaded into slot A died the same way**: black screen, no USB, and — not being a TBYB image — nothing
  to fall back to; the button was needed. B/C therefore require Auris to read settings (and any future blob) without
  a direct XIP pointer, or to map the region through the translation, *before* the first partitioned release.
- **The way back works**: Auris written at `0x0` over the partition table booted as before, same serial, and the
  settings set before the whole round were still there (user) — partitioning, slot writes and the way back never
  touched `0xFF0000`.
- Times: a 95-sector Auris image to a slot in 6.4 s, 7.5 s with read-back — the same as option A.
- Not run: a power cycle after the buy (a soft reboot only); Auris built as TBYB.

### Spike 3 results — migrating to A/B through the loader alone (2026-10-02, home PC, real Pod)

`PicobootClient migrate <pt.uf2> <image.uf2>` writes the partition table (the `absolute`-family UF2 from
`picotool partition create`, refused unless it lies in the first 8 KB) and then the image into slot A — no picotool,
no button: what Service would do to move a Pod in the field. `--stop-after pt|half` reboots part way on purpose.
Starting point: real Auris in today's flat layout, slot B wiped of spike 2's leftovers.

- **Cut right after the partition table** (old Auris half overwritten, nothing valid in slot A): the boot ROM found
  no bootable image and came up in the loader by itself, ~1 s after the reboot (with its drive enabled this time —
  nobody asked for it off). **Retrying from there completed the migration**: `OLD` started from slot A.
- **Cut half way through the image, written front to back: not safe.** With real Auris (47 of 95 sectors) the Pod
  did *not* come back — nothing on USB, the button was needed. The boot ROM evidently started the half image. The
  same cut with the 8-sector test image (hashed or not) did come back to the loader, so what makes the Auris half
  bootable is **not understood** — but the writer must not depend on it either way.
- **Fix, on the writer's side: erase the slot's first sector first, write it last.** That sector holds the
  `IMAGE_DEF` that makes a slot bootable at all, so any interruption leaves no image there. With it, the same cut
  on real Auris came straight back to the loader (~1 s). Service's writer should do this for every slot write, not
  only the migration.
- **`pico_hash_binary` proved nothing here**: the 8-sector image half-cut came back to the loader with and without
  the hash. Not pursued further — head-last makes it unnecessary for this purpose.
- **A TBYB image that hangs during the migration**, with no other slot to fall back to: the boot ROM's watchdog
  fired and the Pod came up **in the loader** 17.8 s after the reboot — retryable, no button.
- **A TBYB image bought after migration** (`NEW` in A) stayed after a reboot; flags `0x00` (no other slot to erase).
- Back to today's flat layout by writing Auris at `0x0`: works; Auris enumerated, same serial.

**Conclusion: the one-time move to A/B can be an ordinary Service-driven update.** Every interruption point tested
ends in either the old layout or the loader, never a Pod that needs the button — *provided* the writer writes the
first sector last. The update proper inherits the same rule.

### Settings reads from a slot — remapping the last XIP window (2026-10-02, home PC, real Pod)

What the boot ROM leaves in the QMI's four 4 MB translation windows (keys `a`/`m` of the `fw-update-tbyb` brick):

| Booted from | ATRANS0 | ATRANS1–3 |
|---|---|---|
| Slot A | base `0x002000`, size `0x1FE000` | size 0 (base `0x200000`) |
| Slot B | base `0x200000`, size `0x1FE000` | size 0 (base `0x3FE000`) |

Size 0 means every access through that window is a bus error — the fault spike 2 hit at `0x10FF0000`.
**Writing ATRANS3 back to its reset value** (`0x04000C00`: base `0xC00000`, size 4 MB, one to one) and invalidating
the XIP cache (it is virtually addressed) **made an XIP pointer read of `0xFF0000` return the settings record,
byte-identical to the raw flash read, from slot A and from slot B.** The register is writable from the running
firmware. So the Auris side of option C is one register write early in boot (it covers the blob region at
`0x800000` too, with ATRANS2), not a rework of the storage reads. Not yet checked: that ATRANS3 survives Auris's
own settings writes (`flash_range_erase`/`program` go through ROM routines that leave and re-enter XIP).

## Verdict after the spikes (2026-10-03)

**Recommended: option C** — Service writes the inactive A/B slot through the boot ROM's loader and reboots it with
`FLASH_UPDATE`; Auris is a TBYB image that buys itself once it has proven it works. Every piece was confirmed on the
real Pod above, and no path in it needs the BOOTSEL button.

How the options compare now:

- **A (loader, flat layout)** — works today with no firmware change. A failed *transfer* is harmless (the Pod stays
  in the loader, retryable), but an image that writes fine and then crashes or never reaches USB can only be
  recovered with the button and a manual flash.
- **C (loader + A/B + TBYB)** — same transfer as A, plus automatic recovery from a bad image: one try, then back to
  the previous slot (or to the loader during the migration). Costs a contained firmware change, the one-time
  migration (an ordinary Service-driven update, spike 3), and a 2 MB per-slot image ceiling (~380 KB today).
- **B (Auris writes its own slot over the Bulk channel)** — not worth it: everything C needs plus the Bulk channel
  and its pause protocol, firmware-side flash writing, ~5 s of frozen UI, and a writable writer instead of a ROM one.
  Its one gain (the Pod never leaves USB) is covered by the loader keeping the Pod's serial.
- **A now, C later** stays possible: the ATRANS fix is harmless in the flat layout and can ship first, and the
  migration is just another update — but every update shipped under A has no safety net.

What the update looks like: Service commands the Pod into the loader (it stops being an Auris device), writes the
inactive slot (~7.5 s with read-back), reboots it into the trial; the new image starts and buys itself. Roughly
10–15 s with the Pod unusable — Service and Nexus should show *updating*, not *disconnected*. The loader enforces
nothing, so Service decides where to write and must know which slot is live.

Rules for Service's writer:

- Only the inactive slot, never the running one; never past the 4 MB image budget; never the settings region.
- Take only `rp2350-arm-s` UF2 blocks — skip the `absolute` block pico-sdk 2.x adds at `0x10FFFF00`.
- Erase the slot's first sector first and write it last (spike 3), for every slot write, migration or not.
- Verify by read-back before rebooting; a verify failure leaves the Pod in the loader, retryable.
- Buying erases the other slot: TBYB guards the trial, it is not a "roll back to the last version" feature.

Work to build (no feasibility questions left):

- **Auris**: map ATRANS3 (and ATRANS2 for the blob region) one to one early in boot; build as a TBYB image; buy
  itself at the chosen moment.
- **Pod ↔ Service protocol**: a "reboot into the loader" command; Auris reporting its booted slot (one
  `rom_get_boot_info` call) — in the handshake, most simply.
- **Service**: discover the loader by its interface GUID and match it to the Pod by serial; the writer above; the
  one-time migration; an *updating* state that is not surfaced as a disconnect.
- **Nexus**: the update flow and progress, on the pushed-event model (root `CLAUDE.md` §4.1).

Open points:

- When Auris buys itself — proposed: after its first successful handshake with Service, so "boots but never talks
  to Service" also falls back.
- Whether ATRANS3 survives Auris's own settings writes (the ROM flash routines leave and re-enter XIP) — to be
  checked in the Auris change itself.
- A power cycle during the trial and after the buy — only soft reboots were tested.
- Why a half-written Auris image was started while the half test image was not — unexplained; writing the first
  sector last makes it irrelevant.
- Still open from the top of this note: the Pod-side *updating* state and whether the paired audio link suspends,
  the command syntax and progress events, and where the image comes from and how it is checked (signature,
  integrity) before Service reads it.
