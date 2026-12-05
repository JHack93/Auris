// Persistence for the Pod-owned settings (pod_settings.h): an append-only JOURNAL of fixed-size
// slots across the whole settings region.
//
// Each save writes a complete record - the entire settings set, never a delta - into the next
// slot, carrying a sequence number and a CRC. The highest valid sequence found at boot is live.
// There is no separate "which slot is active" marker anywhere, deliberately: a third location is
// a third thing to keep consistent, and the failure it would introduce (marker updated, record
// not) is exactly the one this scheme exists to avoid.
//
// WHY A JOURNAL RATHER THAN TWO FIXED RECORDS. NOR flash programs by clearing bits and can only
// set them back by erasing, and erase granularity is the 4 KB sector - there is no page erase.
// Writing a record to a FIXED address therefore means erasing 4 KB for two dozen bytes, every
// time. Appending into a still-erased slot needs no erase at all, so only the save that lands on
// the first slot of a sector pays for one. The cost is bimodal, not averaged: most saves are a
// page program, and one in SLOTS_PER_SECTOR is an erase plus a program. See docs/pod/09-runtime-tunables.md §9.5.
//
// A power cut cannot lose settings, at any point in the sequence. The previous record stays whole
// and readable in its own slot until the new one is fully written AND read back verified; a torn
// write leaves a record whose CRC fails, which the scan simply skips. The same holds across the
// erase that reclaims a sector, because the sector being erased is never the one holding the live
// record. It is also why a watchdog reboot mid-write is harmless rather than something to
// engineer around.
//
// The slot geometry, and the single invariant it exists to enforce, are in settings_store.c.
#pragma once

#include <stdbool.h>

#include "pod_settings.h"

// Bumped whenever pod_settings_values_t changes shape. A record of a layout this firmware knows how
// to read is carried forward (settings_store.c reads layout 1); any other is treated as absent, so
// the Pod falls back to defaults rather than reading one field's bytes as another's.
// Layout 2, the first after Pod firmware 1.0.0, added the touch lock.
#define POD_SETTINGS_LAYOUT_VERSION 2

typedef enum
{
    POD_SETTINGS_LOAD_ABSENT,   // no valid record (blank flash, failed CRC, unknown layout); *out untouched
    POD_SETTINGS_LOAD_CURRENT,  // a record of today's layout; *out is it
    POD_SETTINGS_LOAD_MIGRATED, // an older layout; the fields it had are in *out, the rest untouched.
                                // Nothing was written: the caller marks the set dirty so the next
                                // commit saves it in today's layout.
} pod_settings_load_t;

// The caller fills *out with defaults first; a load overwrites what the stored record holds.
pod_settings_load_t pod_settings_store_load(pod_settings_values_t *out);

// Writes to whichever slot is not currently live. False if flash refused the write
// (storage/flash_raw.h), in which case what was already stored remains intact.
bool pod_settings_store_save(const pod_settings_values_t *values);
