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

// Erase the 4 KB sector at flash_offset and program len bytes into it. Caller-side contract:
//
//   - flash_offset must be sector-aligned and inside the writable regions (flash_layout.h).
//     Anything else returns false without touching flash; the image that is currently executing
//     is not reachable from here by construction.
//   - data must live in RAM. A pointer into flash - which is where a `const` array lands - is
//     unreadable for the duration of the erase, so passing one faults rather than misbehaving.
//   - len must be <= FLASH_SECTOR_SIZE. It is padded up to a whole page internally.
//
// Returns false if the request is rejected, or if flash_safe_execute could not get the other core
// into a safe state in time. A false return means nothing was written and the previous contents
// of the sector are intact.
bool pod_flash_raw_commit_sector(uint32_t flash_offset, const void *data, size_t len);
