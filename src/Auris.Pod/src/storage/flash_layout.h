// The Pod's flash map. One file, absolute addresses, no arithmetic on SDK constants.
//
// 16 MB (boards/waveshare_rp2350_touch_amoled_143.h), of which the firmware image currently
// occupies ~27 KB:
//
//   0x000000  +------------------------  firmware image, grows up
//             |  ~27 KB today - bounded at 4 MB by the post-build check in CMakeLists.txt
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
// Why the blob region exists with nothing in it: reserving address space is free, choosing it
// late is a migration. There is no confirmed blob today - fonts, string tables, themes and icons
// are all compiled into the image, and Service-owned calibrations are live-pushed and
// deliberately never persisted (CLAUDE.md §9.1). The plausible future occupant that would
// dominate the sizing is a firmware-update staging area (root CLAUDE.md §5.3 earmarks the Bulk
// channel for exactly that), which needs room for a whole image. So the space is named and left
// alone, per §9.1's own rule that a flash layer with no caller is infrastructure whose hazards
// are easier to get right against a real use than in the abstract.
#pragma once

#include <stdint.h>

#include "hardware/flash.h" // FLASH_SECTOR_SIZE, FLASH_PAGE_SIZE

// Offsets are from the start of flash, which is what the hardware_flash API takes. The XIP
// window (XIP_BASE) is only needed to READ them back, which is a plain pointer dereference.
#define POD_FLASH_IMAGE_LIMIT 0x400000u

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
