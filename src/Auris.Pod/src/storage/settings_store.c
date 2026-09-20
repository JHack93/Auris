#include "storage/settings_store.h"

#include <stddef.h>
#include <string.h>

#include "hardware/flash.h"
#include "hardware/regs/addressmap.h" // XIP_BASE

#include "storage/flash_layout.h"
#include "storage/flash_raw.h"

#define SETTINGS_MAGIC 0x53504100u // "\0APS" little-endian: Auris Pod Settings

// The CRC covers every byte before it, so the field order here is part of the stored format.
typedef struct
{
    uint32_t magic;
    uint16_t layout_version;
    uint16_t payload_bytes; // sizeof(pod_settings_values_t) as the WRITER saw it
    uint32_t sequence;      // higher wins; see pick_live_slot
    pod_settings_values_t values;
    uint32_t crc32;
} settings_record_t;

_Static_assert(sizeof(settings_record_t) <= FLASH_SECTOR_SIZE, "record must fit one sector");

// Which slot the live record came from, and its sequence. Held so a save can write the OTHER one
// without re-reading, and so the sequence keeps advancing across saves within a session.
static uint32_t s_live_sequence = 0;
static bool s_live_slot_is_a = false;
static bool s_have_live = false;

// Bitwise rather than table-driven: the payload is a couple of dozen bytes, so the 1 KB table
// would cost more flash than the whole record and buy time nobody is waiting for.
static uint32_t crc32_of(const void *data, size_t len)
{
    const uint8_t *p = (const uint8_t *)data;
    uint32_t crc = 0xFFFFFFFFu;
    for (size_t i = 0; i < len; i++)
    {
        crc ^= p[i];
        for (int bit = 0; bit < 8; bit++)
        {
            const uint32_t mask = -(crc & 1u);
            crc = (crc >> 1) ^ (0xEDB88320u & mask);
        }
    }
    return ~crc;
}

// Flash is memory-mapped, so reading a record is a pointer dereference with none of a write's
// hazards - no lockout, no parked core, no freeze. Only writes are dangerous.
static const settings_record_t *slot_at(uint32_t flash_offset)
{
    return (const settings_record_t *)(XIP_BASE + flash_offset);
}

static bool record_is_valid(const settings_record_t *rec)
{
    if (rec->magic != SETTINGS_MAGIC)
    {
        return false;
    }
    if (rec->layout_version != POD_SETTINGS_LAYOUT_VERSION)
    {
        return false;
    }
    if (rec->payload_bytes != sizeof(pod_settings_values_t))
    {
        return false;
    }
    const size_t covered = offsetof(settings_record_t, crc32);
    return crc32_of(rec, covered) == rec->crc32;
}

bool pod_settings_store_load(pod_settings_values_t *out)
{
    const settings_record_t *a = slot_at(POD_FLASH_SETTINGS_SLOT_A);
    const settings_record_t *b = slot_at(POD_FLASH_SETTINGS_SLOT_B);
    const bool a_ok = record_is_valid(a);
    const bool b_ok = record_is_valid(b);

    const settings_record_t *live = NULL;
    if (a_ok && b_ok)
    {
        // Both valid means a previous save completed while the older slot was still intact, which
        // is the normal steady state rather than an anomaly. The sequence decides. It is a 32-bit
        // counter advanced once per commit, and commits are user-initiated panel closes, so the
        // wrap it could theoretically suffer is not reachable in the life of the hardware.
        const bool a_wins = a->sequence >= b->sequence;
        live = a_wins ? a : b;
        s_live_slot_is_a = a_wins;
    }
    else if (a_ok)
    {
        live = a;
        s_live_slot_is_a = true;
    }
    else if (b_ok)
    {
        live = b;
        s_live_slot_is_a = false;
    }

    if (live == NULL)
    {
        // Blank flash on a new device, or both slots unreadable. Either way the caller's defaults
        // stand, and the first save will take slot A.
        s_have_live = false;
        s_live_sequence = 0;
        s_live_slot_is_a = false;
        return false;
    }

    memcpy(out, &live->values, sizeof(*out));
    s_live_sequence = live->sequence;
    s_have_live = true;
    return true;
}

bool pod_settings_store_save(const pod_settings_values_t *values)
{
    // Always the slot that is not live, so a failure part-way through leaves the live one whole.
    const uint32_t target = (s_have_live && s_live_slot_is_a) ? POD_FLASH_SETTINGS_SLOT_B
                                                              : POD_FLASH_SETTINGS_SLOT_A;

    settings_record_t rec = {
        .magic = SETTINGS_MAGIC,
        .layout_version = POD_SETTINGS_LAYOUT_VERSION,
        .payload_bytes = (uint16_t)sizeof(pod_settings_values_t),
        .sequence = s_live_sequence + 1u,
    };
    memcpy(&rec.values, values, sizeof(rec.values));
    rec.crc32 = crc32_of(&rec, offsetof(settings_record_t, crc32));

    // rec is on the stack, i.e. in RAM - which flash_raw requires, since a source in flash would
    // be unreadable while the erase runs.
    if (!pod_flash_raw_commit_sector(target, &rec, sizeof(rec)))
    {
        return false;
    }

    s_live_sequence = rec.sequence;
    s_live_slot_is_a = (target == POD_FLASH_SETTINGS_SLOT_A);
    s_have_live = true;
    return true;
}
