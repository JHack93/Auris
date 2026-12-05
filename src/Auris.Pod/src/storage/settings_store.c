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
    uint32_t sequence;      // strictly increasing; the highest valid one is live
    pod_settings_values_t values;
    uint32_t crc32;
} settings_record_t;

// Layout 1, as firmware before the touch lock wrote it: the same header around an 8-byte payload
// that is byte for byte the first 8 bytes of today's (pod_settings.h). Read only, to carry a Pod's
// settings across the update; it is never written (docs/pod/09-runtime-tunables.md §9.5).
#define POD_SETTINGS_LAYOUT_V1 1
#define POD_SETTINGS_V1_PAYLOAD_BYTES 8u

typedef struct
{
    uint32_t magic;
    uint16_t layout_version;
    uint16_t payload_bytes;
    uint32_t sequence;
    uint8_t values[POD_SETTINGS_V1_PAYLOAD_BYTES];
    uint32_t crc32;
} settings_record_v1_t;

_Static_assert(sizeof(settings_record_v1_t) == 24, "layout 1's record size is fixed by the Pods that wrote it");
_Static_assert(offsetof(pod_settings_values_t, reserved) + 1u == POD_SETTINGS_V1_PAYLOAD_BYTES,
               "layout 1's payload is the prefix of today's, up to and including `reserved`");

// ---------------------------------------------------------------------------------------------
// Slot geometry. The single invariant everything below rests on:
//
//     A SLOT BOUNDARY MUST ALWAYS COINCIDE WITH AN ERASE BOUNDARY.
//
// Erase granularity is the 4 KB sector and cannot be smaller - there is no page erase. So if a
// record straddled a sector boundary, erasing one of those sectors to reclaim its old records
// would destroy part of a record living in the other, and no amount of care elsewhere could
// recover it. That is a correctness failure, not an inefficiency.
//
// Power-of-two slots are what make it impossible rather than merely forbidden: they tile 4096
// exactly, so slot n always starts and ends inside one sector, and the last slot of a sector ends
// precisely on its boundary. A three-page slot would fit five times into a sector and leave a
// ragged page that a sixth record would spill out of - safe only if someone remembers to check.
// The same reasoning as the one-transfer-one-frame rule in docs/pod/02-usb-transport.md §2.3: prefer a shape that cannot
// express the bad state over a guard that has to notice it.
//
// One record per slot, and one slot per page at the current size, for two further reasons:
//   - A torn write can then only ever damage the record being written. Page programming is
//     internally buffered, so an interrupted program can leave the whole page indeterminate; with
//     two records sharing a page, a power cut could take the previous GOOD record down with the
//     new one. Different pages cannot do that to each other.
//   - Some NOR parts limit how many times a page may be programmed between erases. One program
//     per page, ever, is safe on any part without needing to know what this one specifies.
// Packing several records per page would multiply an endurance figure that is already ~25 million
// saves. There is nothing to buy.
// ---------------------------------------------------------------------------------------------

enum
{
    // Smallest power-of-two multiple of a page that holds a record.
    SLOT_BYTES = sizeof(settings_record_t) <= 256u     ? 256u
                 : sizeof(settings_record_t) <= 512u   ? 512u
                 : sizeof(settings_record_t) <= 1024u  ? 1024u
                 : sizeof(settings_record_t) <= 2048u  ? 2048u
                                                       : 4096u,
    SLOTS_PER_SECTOR = FLASH_SECTOR_SIZE / SLOT_BYTES,
    TOTAL_SLOTS = SLOTS_PER_SECTOR * POD_FLASH_SETTINGS_SECTORS,
};

// If this fires, the record has outgrown a sector and the geometry above no longer applies: slots
// must then become whole SECTORS (sector-aligned, rounded up), journalling stops helping entirely
// because there is nowhere left to append, and every save erases. That case is deliberately not
// implemented - it would be untested code for a situation that, at 16 bytes of payload, is a
// factor of ~250 away. A record approaching sector size is also the signal that this is no longer
// settings but a blob, which docs/pod/09-runtime-tunables.md §9.3's blob region already exists to hold. See docs/pod/09-runtime-tunables.md §9.5.
_Static_assert(sizeof(settings_record_t) <= FLASH_SECTOR_SIZE,
               "settings record outgrew a sector - see docs/pod/09-runtime-tunables.md §9.5 for the whole-sector rule");

// Pinned deliberately. The record size is not just a struct size: it selects SLOT_BYTES above,
// and so the entire on-flash geometry. A field added, or padding introduced by reordering, would
// silently move every slot and make every stored record unreadable - with no symptom beyond
// settings quietly reverting to defaults. Tripping this assert is the intended way to find out
// that POD_SETTINGS_LAYOUT_VERSION needs bumping too.
_Static_assert(sizeof(settings_record_t) == 32, "settings record size is part of the stored format");
// Both layouts share one slot geometry, so a layout-1 record is found where layout 2 looks.
_Static_assert(sizeof(settings_record_v1_t) <= 256u && sizeof(settings_record_t) <= 256u,
               "both layouts select the same slot size");
_Static_assert(FLASH_SECTOR_SIZE % SLOT_BYTES == 0, "slot must tile the sector exactly");
_Static_assert(SLOT_BYTES % FLASH_PAGE_SIZE == 0, "slot must be a whole number of pages");
_Static_assert(SLOTS_PER_SECTOR >= 1, "at least one slot per sector");

// Where the live record is, so a save can advance from it without re-scanning.
static uint32_t s_live_sequence;
static uint32_t s_live_slot;
static bool s_have_live;
// The live record is layout 1, carried forward and not yet saved in today's layout.
static bool s_live_is_v1;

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

static uint32_t slot_offset(uint32_t slot)
{
    return POD_FLASH_SETTINGS_OFFSET + slot * SLOT_BYTES;
}

// Flash is memory-mapped, so reading a record is a pointer dereference with none of a write's
// hazards - no lockout, no parked core, no freeze. Only writes are dangerous, which is why the
// boot scan below can afford to look at every slot.
static const settings_record_t *slot_at(uint32_t slot)
{
    return (const settings_record_t *)(XIP_BASE + slot_offset(slot));
}

static bool record_is_valid(const settings_record_t *rec)
{
    // Magic first, so an erased slot (all 0xFF) costs four bytes to reject rather than a CRC over
    // the whole record. Most slots are erased for most of the region's life.
    if (rec->magic != SETTINGS_MAGIC)
    {
        return false;
    }
    // A record written by a layout this firmware does not know is treated as absent rather than
    // reinterpreted. It stays in flash, ignored, until its sector comes round in the rotation -
    // harmless, because the scan skips it and the sequence comparison never sees it.
    if (rec->layout_version != POD_SETTINGS_LAYOUT_VERSION)
    {
        return false;
    }
    if (rec->payload_bytes != sizeof(pod_settings_values_t))
    {
        return false;
    }
    return crc32_of(rec, offsetof(settings_record_t, crc32)) == rec->crc32;
}

// The header is shared, so the magic, version and size are read through the layout-1 shape too.
static bool record_v1_is_valid(const settings_record_v1_t *rec)
{
    return rec->magic == SETTINGS_MAGIC && rec->layout_version == POD_SETTINGS_LAYOUT_V1 &&
           rec->payload_bytes == POD_SETTINGS_V1_PAYLOAD_BYTES &&
           crc32_of(rec, offsetof(settings_record_v1_t, crc32)) == rec->crc32;
}

pod_settings_load_t pod_settings_store_load(pod_settings_values_t *out)
{
    const settings_record_t *live = NULL;
    bool live_is_v1 = false;
    uint32_t live_slot = 0;
    uint32_t best_sequence = 0;

    for (uint32_t slot = 0; slot < TOTAL_SLOTS; slot++)
    {
        const settings_record_t *rec = slot_at(slot);
        // Sequences continue across layouts (a save always takes the live one plus one), so a
        // layout-1 record competes on the same terms: once a layout-2 record has been saved after
        // it, it is never live again.
        const bool is_v1 = !record_is_valid(rec) && record_v1_is_valid((const settings_record_v1_t *)rec);
        if (!is_v1 && !record_is_valid(rec))
        {
            continue;
        }
        // Highest sequence wins. It is a 32-bit counter advanced once per commit, and commits are
        // user-initiated panel closes, so the wrap it could theoretically suffer is not reachable
        // in the life of the hardware - no wrap-safe comparison is warranted here.
        if (live == NULL || rec->sequence > best_sequence)
        {
            live = rec;
            live_is_v1 = is_v1;
            live_slot = slot;
            best_sequence = rec->sequence;
        }
    }

    if (live == NULL)
    {
        // Blank region on a new device, every record failing its CRC, or an unknown layout. Either
        // way the caller's defaults stand and the first save takes slot 0.
        s_have_live = false;
        s_live_is_v1 = false;
        s_live_sequence = 0;
        s_live_slot = 0;
        return POD_SETTINGS_LOAD_ABSENT;
    }

    s_live_sequence = best_sequence;
    s_live_slot = live_slot;
    s_have_live = true;
    s_live_is_v1 = live_is_v1;

    if (live_is_v1)
    {
        // Layout 1's payload is today's prefix: copy it over the caller's defaults, which then
        // stand for every field it did not have. Nothing is written here - this runs at boot, in
        // the enumeration window where a flash write is fatal (pod_settings.h) - the caller marks
        // the set dirty and the next commit saves it as layout 2.
        memcpy(out, ((const settings_record_v1_t *)live)->values, POD_SETTINGS_V1_PAYLOAD_BYTES);
        return POD_SETTINGS_LOAD_MIGRATED;
    }

    memcpy(out, &live->values, sizeof(*out));
    return POD_SETTINGS_LOAD_CURRENT;
}

bool pod_settings_store_save(const pod_settings_values_t *values)
{
    // Always the NEXT slot, never the live one. Advancing by exactly one is what makes the erase
    // rule below sufficient: the only slot that can ever need an erase is the first of a sector,
    // because reaching it means the previous save filled the sector before it. The one exception
    // below jumps to a sector start, which the same rule erases.
    uint32_t target = s_have_live ? ((s_live_slot + 1u) % TOTAL_SLOTS) : 0u;
    if (s_have_live && s_live_is_v1)
    {
        // The first save after carrying a layout-1 record forward starts the next sector instead.
        // Firmware that only knows layout 1 — after an A/B rollback or a downgrade — keeps that
        // record live and writes the slot after it next; were our record there, its program would
        // land on unerased flash and every save it made would fail. A fresh sector leaves that slot
        // erased, and when the older firmware's writes reach this sector, its erase removes our
        // unreadable record (docs/pod/09-runtime-tunables.md §9.5). The live record is in the
        // sector before, so the erase below cannot touch it.
        target = ((s_live_slot / SLOTS_PER_SECTOR + 1u) * SLOTS_PER_SECTOR) % TOTAL_SLOTS;
    }
    const uint32_t target_offset = slot_offset(target);

    if (target % SLOTS_PER_SECTOR == 0)
    {
        // Erasing this sector cannot touch the live record: the live one is in the sector before
        // the target's (guaranteed by >= 2 sectors, flash_layout.h).
        // That is the whole A/B guarantee, generalised - the previous record stays whole and
        // readable until the new one is fully written and verified, including across the wrap
        // from the last slot of the region back to the first.
        if (!pod_flash_raw_erase_sector(target_offset))
        {
            return false;
        }
    }
    // Every other slot in the sector is already erased, by that same erase. So the common case -
    // SLOTS_PER_SECTOR-1 saves out of every SLOTS_PER_SECTOR - programs only, and never pays for
    // an erase at all.

    settings_record_t rec = {
        .magic = SETTINGS_MAGIC,
        .layout_version = POD_SETTINGS_LAYOUT_VERSION,
        .payload_bytes = (uint16_t)sizeof(pod_settings_values_t),
        .sequence = s_live_sequence + 1u,
    };
    memcpy(&rec.values, values, sizeof(rec.values));
    rec.crc32 = crc32_of(&rec, offsetof(settings_record_t, crc32));

    // rec is on the stack, i.e. in RAM - which flash_raw requires, since a source in flash would
    // be unreadable while the operation runs.
    if (!pod_flash_raw_program(target_offset, &rec, sizeof(rec)))
    {
        return false;
    }

    // Read back through XIP and re-validate before believing it. Cheap (a plain memory read) and
    // it closes the one gap the scheme otherwise has: a program that reported success but did not
    // take - programming can only clear bits, so a slot that was not truly erased would silently
    // store something other than what was asked for.
    //
    // Failing here is safe rather than destructive. The new record does not become live, because
    // the next scan will reject it on exactly the same check; the previous record is untouched in
    // its own slot and stays live. The caller is told, and the values remain dirty in RAM.
    if (!record_is_valid(slot_at(target)) || slot_at(target)->sequence != rec.sequence)
    {
        return false;
    }

    s_live_sequence = rec.sequence;
    s_live_slot = target;
    s_have_live = true;
    s_live_is_v1 = false;
    return true;
}
