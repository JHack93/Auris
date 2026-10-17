# 10. Firmware Update

Decided 2026-10-03; **the Pod side is built and hardware-confirmed the same day, firmware 0.6.0** (§10.6 for what was checked). The cross-cutting contract is [root §5.7](../root/05-interoperability.md); the Service side is [service §23](../service/23-pod-firmware-update.md) and the Nexus side [nexus §11](../nexus/11-updates.md), both built the same day. The design was measured on a real Pod in three spikes (branch `spike/pod-firmware-update`, commit `adebcdf`, kept: test firmware in `tools/debug/fw-update-bootsel` and `tools/debug/fw-update-tbyb`, run-by-run notes in that branch's `docs/clipboard/nexus-firmware-update.md`).

## 10.1 The decision, and the options it beat

The image is delivered by the **RP2350 boot ROM's USB loader** (PICOBOOT) and written into the **inactive one of two A/B slots** as a **try-before-you-buy (TBYB)** image. Three shapes were compared:

- **Loader only, today's single-image layout.** Works with no firmware change. A failed transfer is harmless, but an image that writes fine and then crashes, or never reaches USB, can be recovered only with the BOOTSEL button and a manual flash.
- **Loader + A/B + TBYB — chosen.** The same transfer, plus automatic recovery from a bad image. Costs the firmware work below and a one-time layout migration that turned out to be an ordinary update (§10.4).
- **Auris writing its own inactive slot, image streamed over the Bulk channel.** Everything the chosen shape needs plus the Bulk channel and its pause protocol on both sides, firmware-side flash writing at ~54 ms of whole-device freeze per sector ([§9.3](09-runtime-tunables.md), ~5 s for today's image), and a writer that can itself be broken instead of one in ROM. Its one gain — the Pod never leaves USB — is covered by the loader keeping the Pod's serial (§10.2).

## 10.2 Entering the loader

`rom_reset_usb_boot(0, 0x01)` (bit 0 disables the mass-storage drive) reboots into the loader with no button. Measured: it enumerates as `USB\VID_2E8A&PID_000F`, "RP2350 Boot", bound to WinUSB by Windows itself, no drive letter, **with the same USB serial as Auris** (the chip's unique ID) — so Service matches the loader to the Pod it just commanded. The physical button stays the last-resort recovery, as today.

**It is triggered by one Service command, `EnterLoader`** ([root §5.7](../root/05-interoperability.md); no payload, pinned, [service §16.1](../service/16-pod-protocol.md)). On receiving it the Pod:

1. leaves whatever it shows, ignores touch, and draws the *updating* screen — a status icon with text (the text says not to unplug);
2. **waits until that frame is completely on the panel** — rendering done and the last transfer to the display finished. The display is updated in partial chunks ([§4.2](04-display-rendering.md)), so rebooting earlier could freeze a half-drawn frame;
3. sends `EnterLoaderAck`, lets that frame leave the endpoint, then calls `rom_reset_usb_boot`.

As built: Core 0 moves the link to `POD_LINK_UPDATING`, which ignores every later frame and bus event. Core 1 sees it in its snapshot, builds the screen on LVGL's system layer — above the main screen and the settings panel, so neither needs to know — renders it at once (`lv_port_render_now`, which returns with the bus idle), and stops servicing LVGL, so no touch is read and nothing is mid-transfer at the reboot. It reports `POD_INTENT_LOADER_READY` on the intent ring, and Core 0 acks and reboots; the ack's delivery is waited for up to the stall timeout ([§2.7](02-usb-transport.md)). Lifting idle dimming is the only brightness change: the screen shows at the user's own brightness. Files: `src/ui/updating_screen.c`, `control_link.c` (`enter_loader`), `core1/core1_main.c`. The icon is Material's `downloading` (`AURIS_ICON_UPDATING`, 128 px); the label sits where every status label does (`ui/status_layout.h`, top edge 57 px below centre, growing downwards; positions judged on the panel by the user). Measured: the ack arrives within a millisecond of `EnterLoader`, the loader appears ~0.8 s later with the Pod's serial and no drive, and the *updating* screen stays on the panel for as long as the Pod is in the loader.

**The command must be handled in every state, including an incompatible session** ([root §5.6](../root/05-interoperability.md)): its message ID and layout never change, and the firmware accepts it whatever `protocol_version` the session negotiated. An incompatible Pod is precisely one Service needs to update.

A boot ROM entered because no bootable image exists (an interrupted write, §10.4) comes up with its drive enabled; Service does not care, it uses the PICOBOOT interface either way.

## 10.3 Running from a slot: address translation

The boot ROM runs a slot through the QMI's address translation: XIP window 0 (`0x10000000`) is mapped onto the slot, so the same image, linked at `0x10000000`, runs from A or B unchanged. **It sets the other three 4 MB windows to size 0**, so every XIP access outside the running slot is a bus error. Measured:

| Booted from | ATRANS0 | ATRANS1–3 |
|---|---|---|
| Slot A | base `0x002000`, size `0x1FE000` | size 0 |
| Slot B | base `0x200000`, size `0x1FE000` | size 0 |

That breaks Auris as it is: `settings_store.c` reads records through `XIP_BASE + 0xFF0000`. Loaded into a slot unchanged, Auris hard-faulted before the display or USB came up. **The fix is to restore ATRANS3 (and ATRANS2, for the blob region at `0x800000`) to their one-to-one reset values early in boot and invalidate the XIP cache** (it is virtually addressed). Measured: `qmi_hw->atrans[3] = 0x04000C00` plus `xip_cache_invalidate_all()` made an XIP read of `0xFF0000` byte-identical to a raw flash read, from slot A and from slot B. Writes are unaffected: `flash_raw.c` uses physical offsets, which do not go through the translation. Harmless in the flat layout, where those windows already are one to one.

Built as `storage/xip_map.c`, called first thing in `main()`, and again after the confirm (§10.5). Hardware-confirmed: Auris boots from either slot; a settings save made from a slot reads back and survives a reset, so the remap survives the SDK's flash routines leaving and re-entering XIP.

## 10.4 The one-time move to slots

Every Pod moves once from the single image at `0x0` to the A/B layout, through the loader alone: Service writes the partition table (8 KB at `0x0`), then the image into slot A. Every interruption point tested ended either in the old layout or in the loader, retryable, never needing the button — **provided the slot's first sector is erased first and written last**:

- Cut right after the partition table: no bootable image, the boot ROM came up in the loader by itself (~1 s); a retry completed the move.
- Cut half way through Auris written front to back: **the Pod was stuck** — nothing on USB, button needed. The boot ROM started the half image. The same cut on an 8-sector test image did not do this; why it differs is not understood.
- The same Auris cut with the first sector (which holds the `IMAGE_DEF` that makes a slot bootable at all) erased first and written last: back in the loader by itself (~1 s). This rule applies to every slot write, not only the migration ([service §23.3](../service/23-pod-firmware-update.md)).
- A TBYB image that hangs during the move, with no other slot to fall back to: the boot ROM's watchdog fired and the Pod came up in the loader after 17.8 s.

`pico_hash_binary` (an image hash the boot ROM checks) made no difference in these tests and is not part of the plan.

The layout is built: `pt.json` beside `CMakeLists.txt` describes it (A at `0x2000`, B at `0x200000`, 2040 KB each, B linked to A), `storage/flash_layout.h` carries the same numbers with static asserts, and every build emits `pt.bin` (the 116-byte table block Service writes at `0x0`) and `pt.uf2` beside the image. The post-build bound is now one slot, 2088960 bytes; today's image is 18% of it. On hardware, a partition table written at `0x0` by picotool read back as intended and Auris booted from both slots.

## 10.5 TBYB, and when Auris confirms itself

Auris is built as a TBYB image (`PICO_CRT0_IMAGE_TYPE_TBYB`). After Service reboots it with `FLASH_UPDATE` naming the new slot, the boot ROM gives it one try with a ~16.7 s watchdog armed; Auris keeps it by calling `rom_explicit_buy`. Measured:

- Not confirmed → the next reboot runs the previous slot.
- Confirmed → kept across reboots, and the boot ROM boots the confirmed slot from then on.
- **The other slot is not reliably erased.** The SDK documents the ROM's buy as erasing the other slot's first sector **only when the new image is a version downgrade**. The spike saw `OTHER_ERASED`, and one bring-up confirm erased it too, but six consecutive confirms in alternating slots (2026-10-03) all left the other image in place, and a same-version 0.8.0 trial confirmed in slot B erased slot A (2026-10-10). Service never relies on either outcome ([service §23.3](../service/23-pod-firmware-update.md)).
- Hangs before USB → reset after ~17 s, previous slot.
- Starts its own watchdog first (as Auris does, [§3.4](03-multicore.md)), then hangs → reset by that watchdog (2 s in the test), previous slot. An unconfirmed TBYB image is never chosen on a normal boot, so the fallback holds whichever watchdog fires.

**Manual installs, checked 2026-10-03.** Development and the beta release notes install by dragging the `.uf2` onto the BOOTSEL drive ([§7](07-toolchain-build.md), [§7.1](07-toolchain-build.md)). Both layouts work with the TBYB image: on a Pod with the partition table, the boot ROM wrote it into the inactive slot by itself; on the single-image layout (no partition table) it went to `0x0`. Either way the image got its trial boot, confirmed after the handshake, and kept booting after a normal reboot.

**The confirm, as built**: `pod_image.c` checks the boot info for a pending buy (`BOOT_TBYB_AND_UPDATE_FLAG_BUY_PENDING`; every other boot does nothing) and calls `pod_flash_raw_buy_image()`, which passes `flash_raw.c`'s 4 KB sector buffer to the ROM as its work area. The first `StateSync` of a session triggers it, which Service sends only once it has accepted the handshake. It runs from `control_link_poll`, outside `tud_task()`, like every flash write here. **The trap**: the SDK's `rom_explicit_buy` already takes the cross-core lockout itself (`flash_safe_execute`). Called from inside another `flash_safe_execute`, the nested lockout waits, with no timeout, for a Core 1 already parked with its interrupts off. During bring-up that wedged the Pod on most confirms, sometimes beyond the watchdog's reach, and it was misread at first as an XIP, clock and watchdog problem. The plain call works: six of six confirms in alternating slots.

**When Auris confirms itself: after its first successful handshake with Service** (user, 2026-10-03), so an image that boots but never talks to Service also falls back. The other candidate, "main loop reached", would not cover that case. To revisit only if the implementation turns up a problem with it. One consequence is known and accepted: Auris replaces the boot ROM's trial watchdog with its own early in boot ([§3.4](03-multicore.md)), so the trial has no deadline — an unconfirmed image runs until it confirms or resets. If Service is gone before the handshake (it is the updater, so this means it crashed or was stopped mid-update), the new image keeps running unconfirmed and the next reboot returns to the previous firmware; Service then sees the old `FirmwareVersion` and the update can simply be offered again.

## 10.6 What the work consisted of (built 2026-10-03, firmware 0.6.0)

- ATRANS2/ATRANS3 remap early in boot (§10.3).
- The A/B layout in `flash_layout.h`, the partition table built with the image (`picotool partition create`), and the post-build bound tightened to a slot (§10.4).
- TBYB build and the confirm call (§10.5).
- The `EnterLoader` command and the *updating* screen (§10.2): a new icon glyph through `tools/icon-gen/`, and the text through the string tables. No booted-slot report is needed — Service reads the slots through the loader ([service §23.3](../service/23-pod-firmware-update.md)).
- The firmware version declared as standard binary info (`pico_set_program_version`, parsed from `src/pod_version.h` by `CMakeLists.txt`), so Service can check a staged image is the version it was asked to install ([service §23.5](../service/23-pod-firmware-update.md)). Added with the Service work; picotool shows it too.
- **All of the above ships in one firmware release, 0.6.0.** Then only two kinds of Pod exist in the field (§10.7): legacy ones, and ones that have every piece. A Pod that has the command therefore also has the updating screen and the address-translation fix, and the single-image layout survives only until each Pod's first update.

Verified on the Pod with picotool standing in for Service's loader client, and the Pod test bench for Service ([§11](11-test-bench.md)). The bench sends `EnterLoader` (`loader enter`) and can withhold the `StateSync` that confirms a trial image (`policy handshake reject`); its suite repeats the fallback check as `trial-boot-fallback`. What was checked:
- `EnterLoader` from an accepted session and from a rejected one;
- the move onto the slots, done by hand;
- a trial image that is never confirmed falling back to the other slot;
- six update-and-confirm rounds alternating A and B, each surviving a reboot;
- a settings save from a slot;
- drag-and-drop installs in both layouts.

Putting legacy firmware (up to 0.5.0) back on a Pod for a test: `picotool erase -a`, then `picotool reboot -u -f` — the loader keeps the partition table it read at boot until it restarts, and refuses the image meanwhile — then `picotool load -x`. Loaded onto a board that still has the A/B table, picotool puts it in partition 1, where a single-image build hangs and only BOOT brings the board back (2026-10-07). Legacy firmware ignores `enter-loader` and has no picotool reset interface, so each trip to the loader is a BOOT press.

## 10.7 Pods already in the field

Service updates every Pod it can, best effort ([root §5.7](../root/05-interoperability.md), [service §23.4](../service/23-pod-firmware-update.md)):

- **Legacy firmware (up to 0.5.0)**: no command, single-image layout, no updating screen. It cannot be told to enter the loader, so the user does it — BOOT + RESET, or holding BOOT while replugging — prompted by Nexus. Service then migrates it to the slots and writes the new image. The display shows whatever it last showed: the normal interface frozen (BOOT + RESET), or black (replug). Accepted: it happens once per Pod.
- **Firmware with the command, single-image layout**: exists only between the first updatable release and that Pod's first update; Service migrates it as part of that update, with the updating screen.
- **A Pod whose image never starts**: the same button path; Service recognises the loader by its serial.

## 10.8 The image's Auris identity

Decided and built 2026-10-08 (`usb_descriptors.c`, values in `usb_descriptors.h`). Auris Service tells an Auris image from any other RP2350 firmware by reading it from flash through the loader ([root §5.8](../root/05-interoperability.md), [service §23.4](../service/23-pod-firmware-update.md)), so the image declares the Pod's USB VID/PID as binary info: one entry under Auris's own tag, `bi_decl(bi_int(BINARY_INFO_MAKE_TAG('A','U'), <id>, 0x12094155))`. The values come from one header shared with `usb_descriptors.c`, so the descriptor and the declaration cannot drift; the entry ID is Auris's own and, like a protocol ID, never changes. `picotool info -a` does not list entries under a tag it does not know (checked 2026-10-09); Service's parser (`PicobinImage`) reads them.

- **Why our own tag**: no clash with the SDK's entries, and the whole pair is one 32-bit value. Rejected: two `bi_int`s under the Raspberry Pi tag with IDs the SDK does not use — it squats on their namespace.
- **Images before it** (0.6.0 onward) carry no such entry; Service recognises them by the SDK's program name, `auris_pod` (the build target's name, never set explicitly): pico-sdk 2.3.1 declares it unless `PICO_NO_BI_PROGRAM_NAME` is set, and `picotool info` on a 0.6.0 build shows it; a Pod holding only an image built before the USB ID entry was recognised by it (2026-10-08). The name string sat ~190 KB into that image, so finding it takes following binary-info pointers, not reading a slot's start.
- Normal and Dev-Release builds declare the same pair.
- **The build type** (added 2026-10-09, [root §5.7](../root/05-interoperability.md)): a second entry under the same tag, `AURIS_BI_ID_BUILD_TYPE`, holds `POD_BUILD_TYPE_ID` — the same value the Pod sends as `Handshake.BuildType` ([service §16.2](../service/16-pod-protocol.md)), from one CMake variable ([§7.2](07-toolchain-build.md)). It lets the PC tell a Dev-Release image from a Release one in a `.uf2` and in a board's flash, where no `Handshake` is available. An image without it (up to 0.7.0) is Release. Checked on both builds 2026-10-09: the parser reads 1 from the Dev-Release `.uf2` and 0 from the Release one.