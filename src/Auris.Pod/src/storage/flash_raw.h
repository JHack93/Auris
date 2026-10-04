// The only place in the firmware that erases or programs flash.
//
// Everything hazardous is concentrated here so it is written and reviewed once, and the surface
// is deliberately narrow: ONE sector per call, never "write this blob". That granularity is what
// keeps the rest of the system safe rather than any cleverness inside the call - see flash_raw.c.
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

// Must be called ON CORE 1, before it can be locked out. Without it flash_safe_execute has no way
// to know what the other core is doing, so it refuses to proceed rather than risking a fault.
bool pod_flash_raw_core1_init(void);

// Two primitives, deliberately separate, because a journal needs them apart: appending a record
// into an already-erased page must NOT erase anything, and that is the whole point of journalling
// (storage/settings_store.c). Erase is the expensive, rare half; program is the cheap, common one.
//
// Shared contract for both:
//
//   - flash_offset must be inside the writable regions (flash_layout.h). Anything else returns
//     false without touching flash, so the image that is currently executing is unreachable from
//     here by construction.
//   - Each takes ONE lock acquisition and parks the other core for its own duration only. Never
//     hoist a loop of these inside a single lock (docs/pod/03-multicore.md §3.4).
//   - A false return means nothing was written and what was there is intact.

// Erase one 4 KB sector. flash_offset must be sector-aligned. This is the ~54 ms operation.
bool pod_flash_raw_erase_sector(uint32_t flash_offset);

// Program into ALREADY-ERASED flash. Does not erase, and cannot: programming only clears bits,
// so any byte that is not still 0xFF will silently fail to take the value asked for. The caller
// owns knowing the target is erased - here, the journal knows because it only ever advances into
// a sector it erased itself.
//
//   - flash_offset must be page-aligned, and the write must not cross a sector boundary: a record
//     spanning two sectors could not be reclaimed without destroying half of itself.
//   - len must be <= FLASH_SECTOR_SIZE; it is padded up to a whole page internally with 0xFF, so
//     the untouched tail of the page stays erased.
//   - data must live in RAM. A pointer into flash - which is where a `const` array lands - is
//     unreadable while the operation runs, so passing one faults rather than misbehaving.
bool pod_flash_raw_program(uint32_t flash_offset, const void *data, size_t len);

// Confirms ("buys") the running try-before-you-buy image through the boot ROM, which rewrites the
// sector holding this image's buy flag - and erases the other slot's first sector, but only when
// this image is a version downgrade (docs/pod/10-firmware-update.md §10.5). The one write outside the writable regions,
// and the boot ROM's rather than ours: it touches only what the ROM decides. Takes the same
// lockout as the two above, by itself; one sector or two, well inside the watchdog's window. Call
// only on a boot with a buy pending (pod_image.h) - false means the ROM refused or the lockout
// failed, and the image stays on trial.
bool pod_flash_raw_buy_image(void);
