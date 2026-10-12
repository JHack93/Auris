#include "tunable_set.h"

#include <stdbool.h>
#include <string.h>

#include "tunables.h"
#include "ui/input_tunables.h"

// ---------------------------------------------------------------------------------------------
// The catalog, as one table built from the contract's list
// ---------------------------------------------------------------------------------------------

enum
{
#define TUNABLE_INDEX(field, group, key, type, def, min, max) IDX_##field,
    AURIS_TUNABLES(TUNABLE_INDEX)
#undef TUNABLE_INDEX
};

typedef struct
{
    uint16_t key;
    uint8_t type;
    int64_t def;
    int64_t min;
    int64_t max;
} catalog_entry_t;

static const catalog_entry_t s_catalog[AURIS_TUNABLE_COUNT] = {
#define TUNABLE_ENTRY(field, group, key, type, def, min, max) {(key), (type), (def), (min), (max)},
    AURIS_TUNABLES(TUNABLE_ENTRY)
#undef TUNABLE_ENTRY
};

// Each field must be as wide as its wire type, or a value the contract allows would not fit where it
// is stored. Checked per group, against the struct that owns it.
#define CHECK_WIDTH_link(field, type) \
    _Static_assert(sizeof(((pod_tunables_t *)0)->field) == AURIS_TUNABLE_TYPE_SIZE(type), #field " width");
#define CHECK_WIDTH_input(field, type) \
    _Static_assert(sizeof(((input_tunables_t *)0)->field) == AURIS_TUNABLE_TYPE_SIZE(type), #field " width");
#define CHECK_WIDTH(field, group, key, type, def, min, max) CHECK_WIDTH_##group(field, type)
AURIS_TUNABLES(CHECK_WIDTH)
#undef CHECK_WIDTH

static int64_t s_adopted[AURIS_TUNABLE_COUNT];

// What the last apply skipped, for the echo. A maximal set holds at most this many entries.
#define MAX_REJECTED (AURIS_TUNABLES_SET_MAX_LENGTH / 4u)

typedef struct
{
    uint16_t key;
    uint8_t type;
    uint8_t reason; // AURIS_TUNABLE_REJECT_REASON_*
} rejected_t;

static rejected_t s_rejected[MAX_REJECTED];
static uint16_t s_rejected_count;

// ---------------------------------------------------------------------------------------------

static int find(uint16_t key)
{
    for (int i = 0; i < (int)AURIS_TUNABLE_COUNT; i++)
    {
        if (s_catalog[i].key == key)
        {
            return i;
        }
    }
    return -1;
}

static bool type_is_signed(uint8_t type)
{
    return type == AURIS_TUNABLE_TYPE_I8 || type == AURIS_TUNABLE_TYPE_I16 || type == AURIS_TUNABLE_TYPE_I32;
}

static int64_t read_value(const uint8_t *p, uint8_t type)
{
    const uint32_t size = AURIS_TUNABLE_TYPE_SIZE(type);
    uint32_t raw = 0;
    for (uint32_t i = 0; i < size; i++)
    {
        raw |= (uint32_t)p[i] << (8u * i);
    }
    if (!type_is_signed(type))
    {
        return (int64_t)raw;
    }
    // Sign-extend from the value's own width.
    const uint32_t sign = 1u << (8u * size - 1u);
    return (int64_t)(int32_t)((raw ^ sign) - sign);
}

static uint8_t *write_entry(uint8_t *p, uint16_t key, uint8_t type, int64_t value)
{
    *p++ = (uint8_t)key;
    *p++ = (uint8_t)(key >> 8);
    *p++ = type;
    const uint32_t raw = (uint32_t)value; // two's complement for the signed types
    for (uint32_t i = 0; i < AURIS_TUNABLE_TYPE_SIZE(type); i++)
    {
        *p++ = (uint8_t)(raw >> (8u * i));
    }
    return p;
}

static int64_t clamp(int64_t value, const catalog_entry_t *entry)
{
    return value < entry->min ? entry->min : (value > entry->max ? entry->max : value);
}

// Hands the adopted values to their owners: the link group is Core 0's and changes at once; the
// input group is Core 1's and is taken between its ticks.
static void push_to_owners(void)
{
    pod_tunables_t link;
    input_tunables_t input;
    memset(&link, 0, sizeof(link));
    memset(&input, 0, sizeof(input));
#define PUSH_link(field) link.field = (__typeof__(link.field))s_adopted[IDX_##field];
#define PUSH_input(field) input.field = (__typeof__(input.field))s_adopted[IDX_##field];
#define PUSH(field, group, key, type, def, min, max) PUSH_##group(field)
    AURIS_TUNABLES(PUSH)
#undef PUSH
#undef PUSH_input
#undef PUSH_link
    pod_tunables_adopt(&link);
    input_tunables_publish(&input);
}

void tunable_set_init(void)
{
    for (uint32_t i = 0; i < AURIS_TUNABLE_COUNT; i++)
    {
        s_adopted[i] = s_catalog[i].def;
    }
    s_rejected_count = 0;
    push_to_owners();
}

uint8_t tunable_set_apply(const uint8_t *payload, uint32_t len)
{
    // The echo's rejection list describes this set alone, whatever its verdict.
    s_rejected_count = 0;

    int64_t next[AURIS_TUNABLE_COUNT];
    bool seen[AURIS_TUNABLE_COUNT];
    for (uint32_t i = 0; i < AURIS_TUNABLE_COUNT; i++)
    {
        next[i] = s_catalog[i].def;
        seen[i] = false;
    }
    rejected_t rejected[MAX_REJECTED];
    uint16_t rejected_count = 0;

    uint32_t offset = 0;
    while (offset < len)
    {
        if (len - offset < 3u)
        {
            return AURIS_BULK_STATUS_MALFORMED;
        }
        const uint16_t key = (uint16_t)(payload[offset] | (payload[offset + 1] << 8));
        const uint8_t type = payload[offset + 2];
        const uint32_t size = AURIS_TUNABLE_TYPE_SIZE(type);
        // A type with no known size cannot even be skipped: the rest of the set is unreadable.
        if (size == 0u || len - offset - 3u < size)
        {
            return AURIS_BULK_STATUS_MALFORMED;
        }
        const int64_t value = read_value(payload + offset + 3, type);
        offset += 3u + size;

        const int i = find(key);
        uint8_t reason = 0;
        if (i < 0)
        {
            reason = AURIS_TUNABLE_REJECT_REASON_UNKNOWN_KEY;
        }
        else if (s_catalog[i].type != type)
        {
            reason = AURIS_TUNABLE_REJECT_REASON_WRONG_TYPE;
        }
        else if (seen[i])
        {
            // A sender bug, not a version mismatch: nothing of this set is trusted.
            return AURIS_BULK_STATUS_DUPLICATE_KEY;
        }

        if (reason != 0)
        {
            // MAX_REJECTED is what a maximal set can hold; a longer one never got past the header.
            if (rejected_count < MAX_REJECTED)
            {
                rejected[rejected_count++] = (rejected_t){.key = key, .type = type, .reason = reason};
            }
            continue;
        }
        seen[i] = true;
        next[i] = clamp(value, &s_catalog[i]);
    }

    memcpy(s_adopted, next, sizeof(s_adopted));
    memcpy(s_rejected, rejected, sizeof(rejected[0]) * rejected_count);
    s_rejected_count = rejected_count;
    push_to_owners();
    return AURIS_BULK_STATUS_OK;
}

uint32_t tunable_set_write_echo(uint8_t *out)
{
    uint8_t *p = out;
    *p++ = (uint8_t)AURIS_TUNABLE_COUNT;
    *p++ = (uint8_t)(AURIS_TUNABLE_COUNT >> 8);
    for (uint32_t i = 0; i < AURIS_TUNABLE_COUNT; i++)
    {
        p = write_entry(p, s_catalog[i].key, s_catalog[i].type, s_adopted[i]);
    }
    *p++ = (uint8_t)s_rejected_count;
    *p++ = (uint8_t)(s_rejected_count >> 8);
    for (uint16_t i = 0; i < s_rejected_count; i++)
    {
        *p++ = (uint8_t)s_rejected[i].key;
        *p++ = (uint8_t)(s_rejected[i].key >> 8);
        *p++ = s_rejected[i].type;
        *p++ = s_rejected[i].reason;
    }
    return (uint32_t)(p - out);
}
