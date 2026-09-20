// Persistence for the Pod-owned settings (pod_settings.h): a two-slot alternating record.
//
// Two 4 KB sectors, each holding one complete record with a sequence number and a CRC. A save
// always writes the slot that is NOT live, then the higher sequence number makes it live. There
// is no separate "which slot is active" marker anywhere, deliberately - a third location is a
// third thing to keep consistent, and the failure it would introduce (marker updated, record
// not) is exactly the one this scheme exists to avoid.
//
// A power cut therefore cannot lose settings. The worst case is a torn write to the inactive
// slot, whose CRC then fails, leaving the previous record still live and still correct. This is
// also why a watchdog reboot mid-write is harmless rather than something to engineer around.
#pragma once

#include <stdbool.h>

#include "pod_settings.h"

// Bumped whenever pod_settings_values_t changes shape. A record whose version does not match is
// treated as absent, so an older Pod updated to newer firmware falls back to defaults rather than
// reading one field's bytes as another's. When there is a real installed base to care about, this
// is the hook a migration goes on - read the old shape, translate, write the new one.
#define POD_SETTINGS_LAYOUT_VERSION 1

// False if no valid record exists (blank flash, failed CRC, or a version mismatch), leaving *out
// untouched. The caller supplies the defaults in that case.
bool pod_settings_store_load(pod_settings_values_t *out);

// Writes to whichever slot is not currently live. False if flash refused the write
// (storage/flash_raw.h), in which case what was already stored remains intact.
bool pod_settings_store_save(const pod_settings_values_t *values);
