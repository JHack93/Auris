// The Pod's flash map. One file, absolute addresses, no arithmetic on SDK constants.
//
// 16 MB (boards/waveshare_rp2350_touch_amoled_143.h):
//
//   0x000000  +------------------------  partition table, 8 KB (pt.json beside CMakeLists.txt)
//   0x002000  +------------------------  slot A, 2040 KB - an image, ~390 KB today
//   0x200000  +------------------------  slot B, 2040 KB - the other image (docs/pod/10-firmware-update.md §10)
//   0x3FE000  +------------------------  unassigned, 8 KB
//   0x400000  |
//             |  ... slack, unassigned - can be given to either neighbour later ...
//   0x800000  +------------------------  blob region, ~8 MB  (RESERVED, NOT BUILT)
//             |
//   0xFF0000  +------------------------  settings, 64 KB (2 sectors used, 14 spare)
//   0xFFFFFF  +------------------------  end of flash
//
// Why absolute rather than "the last N sectors": an address derived from PICO_FLASH_SIZE_BYTES
// moves if that constant is ever revised, and a settings region that moves is a silent factory
// reset on update. These numbers are a contract with every Pod already in the field, so changing
// one is a migration, not an edit.
//
// The slots (docs/pod/10-firmware-update.md §10.1): the boot ROM runs whichever holds the newer confirmed image, mapped
// at XIP_BASE, so one build runs from either; an update is written into the other one by Service,
// through the boot ROM's loader, never by this firmware. Pods that predate the slots hold one image
// at 0x0 instead, and move to this layout once, at their first update (docs/pod/10-firmware-update.md §10.4). The table itself is
// built from pt.json, which must agree with the numbers below.
//
// Why the blob region exists with nothing in it: reserving address space is free, choosing it
// late is a migration. There is no confirmed blob today - fonts, string tables, themes and icons
// are all compiled into the image, and Service-owned calibrations are live-pushed and
// deliberately never persisted (docs/pod/09-runtime-tunables.md §9.1). The plausible future occupant that would
// dominate the sizing is a firmware-update staging area (docs/root/05-interoperability.md §5.3 earmarks the Bulk
// channel for exactly that), which needs room for a whole image. So the space is named and left
// alone, per docs/pod/09-runtime-tunables.md §9.1's own rule that a flash layer with no caller is infrastructure whose hazards
// are easier to get right against a real use than in the abstract.
#pragma once

#include <stdint.h>

#include "hardware/flash.h" // FLASH_SECTOR_SIZE, FLASH_PAGE_SIZE

// Offsets are from the start of flash, which is what the hardware_flash API takes. The XIP
// window (XIP_BASE) is only needed to READ them back, which is a plain pointer dereference.
#define POD_FLASH_PARTITION_TABLE_OFFSET 0x000000u
#define POD_FLASH_PARTITION_TABLE_BYTES  0x002000u

#define POD_FLASH_SLOT_A_OFFSET 0x002000u
#define POD_FLASH_SLOT_B_OFFSET 0x200000u
#define POD_FLASH_SLOT_BYTES    0x1FE000u

// Everything the image and its slots may occupy. Bounds the slots, and the blob region beyond it.
#define POD_FLASH_IMAGE_LIMIT 0x400000u

_Static_assert(POD_FLASH_SLOT_A_OFFSET == POD_FLASH_PARTITION_TABLE_OFFSET + POD_FLASH_PARTITION_TABLE_BYTES,
               "slot A must start right after the partition table");
_Static_assert(POD_FLASH_SLOT_A_OFFSET + POD_FLASH_SLOT_BYTES <= POD_FLASH_SLOT_B_OFFSET,
               "slot A overruns slot B");
_Static_assert(POD_FLASH_SLOT_B_OFFSET + POD_FLASH_SLOT_BYTES <= POD_FLASH_IMAGE_LIMIT,
               "slot B overruns the image budget");
_Static_assert(POD_FLASH_SLOT_A_OFFSET % FLASH_SECTOR_SIZE == 0 && POD_FLASH_SLOT_B_OFFSET % FLASH_SECTOR_SIZE == 0,
               "slots must start on a sector boundary");

#define POD_FLASH_BLOB_OFFSET 0x800000u
#define POD_FLASH_BLOB_BYTES  0x7F0000u

#define POD_FLASH_SETTINGS_OFFSET 0xFF0000u
#define POD_FLASH_SETTINGS_BYTES  0x010000u

// The settings region is a JOURNAL of fixed-size slots, not two fixed records
// (storage/settings_store.c owns the slot arithmetic, because it depends on the record size).
// Which slot is live is decided by the sequence number inside each record, never by anything
// stored elsewhere - there is no third place to keep consistent, and no marker that can survive
// a power cut disagreeing with the record it points at.
#define POD_FLASH_SETTINGS_SECTORS (POD_FLASH_SETTINGS_BYTES / FLASH_SECTOR_SIZE)

// At least two, so that erasing the sector a new record is going into can never touch the sector
// the live record is in. With one sector there would be a window with no valid record anywhere.
_Static_assert(POD_FLASH_SETTINGS_SECTORS >= 2,
               "settings region needs >= 2 sectors for the erase-ahead-of-live guarantee");

// Everything the firmware is allowed to erase. flash_raw refuses anything outside it, so a bad
// offset cannot reach the image that is currently executing (storage/flash_raw.c).
#define POD_FLASH_WRITABLE_FIRST (POD_FLASH_BLOB_OFFSET)
#define POD_FLASH_WRITABLE_END   (POD_FLASH_SETTINGS_OFFSET + POD_FLASH_SETTINGS_BYTES)

_Static_assert(POD_FLASH_SETTINGS_OFFSET % FLASH_SECTOR_SIZE == 0,
               "settings region must start on a sector boundary");
_Static_assert(POD_FLASH_BLOB_OFFSET % FLASH_SECTOR_SIZE == 0,
               "blob region must start on a sector boundary");
_Static_assert(POD_FLASH_BLOB_OFFSET + POD_FLASH_BLOB_BYTES <= POD_FLASH_SETTINGS_OFFSET,
               "blob region overruns the settings region");
_Static_assert(POD_FLASH_WRITABLE_END <= PICO_FLASH_SIZE_BYTES,
               "reserved regions overrun the end of flash - is the board header being picked up?");
_Static_assert(POD_FLASH_IMAGE_LIMIT <= POD_FLASH_BLOB_OFFSET,
               "image budget overlaps the blob region");
