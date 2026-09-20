#include "storage/flash_stress.h"

#if POD_FLASH_STRESS

#include <string.h>

#include "hardware/flash.h"
#include "hardware/regs/addressmap.h" // XIP_BASE
#include "hardware/sync.h"            // __sev
#include "pico/time.h"                // time_us_64

#include "pod_settings.h"
#include "storage/flash_layout.h"
#include "storage/flash_raw.h"

#define SECTOR_COUNT ((POD_FLASH_WRITABLE_END - POD_FLASH_WRITABLE_FIRST) / FLASH_SECTOR_SIZE)

// Distinctive, non-default, and none of it a value the defaults would produce - so "the record
// survived" cannot be confused with "the record was absent and defaults came back", which is
// exactly the confusion a settings test must not permit.
#define PROBE_BRIGHTNESS 37
#define PROBE_DIM_BRIGHTNESS 9
#define PROBE_IDLE_TIMEOUT_S 1234
#define PROBE_ORIENTATION 3
#define PROBE_LANGUAGE_ID 77
#define PROBE_THEME_ID 88

static uint8_t s_sector_buffer[FLASH_SECTOR_SIZE] __attribute__((aligned(4)));
static pod_flash_stress_phase_t s_phase;
static uint32_t s_index;
static uint32_t s_errors;
static uint32_t s_first_bad_sector;

// Timing, kept by the harness rather than read off the panel by a human at the right instant.
// UP on row 4 is uptime, not elapsed sweep time, so it cannot answer this on its own - and asking
// someone to catch a phase transition by eye during a multi-minute run was a bad way to measure
// anything.
static uint64_t s_write_start_us;
static uint32_t s_ms_per_commit;

// A function of BOTH the sector index and the word offset. The sector term is what makes a
// mis-addressed write detectable: a sector correctly written but to the wrong place still
// contains self-consistent data, and would pass any check that only looked within one sector.
static inline uint32_t pattern_word(uint32_t sector, uint32_t word)
{
    return (sector * 0x9E3779B1u) ^ (word * 0x85EBCA6Bu) ^ 0xA5A5A5A5u;
}

static void fill_sector_buffer(uint32_t sector)
{
    uint32_t *words = (uint32_t *)s_sector_buffer;
    for (uint32_t w = 0; w < FLASH_SECTOR_SIZE / sizeof(uint32_t); w++)
    {
        words[w] = pattern_word(sector, w);
    }
}

static bool verify_sector(uint32_t sector)
{
    // Read straight through the XIP window. No staging buffer and no lockout: reading flash is a
    // plain memory access with none of a write's hazards, which is the asymmetry the whole storage
    // design leans on (§9.3).
    const uint32_t offset = POD_FLASH_WRITABLE_FIRST + sector * FLASH_SECTOR_SIZE;
    const uint32_t *words = (const uint32_t *)(XIP_BASE + offset);
    for (uint32_t w = 0; w < FLASH_SECTOR_SIZE / sizeof(uint32_t); w++)
    {
        if (words[w] != pattern_word(sector, w))
        {
            return false;
        }
    }
    return true;
}

static void note_error(uint32_t sector)
{
    if (s_errors == 0)
    {
        s_first_bad_sector = sector;
    }
    s_errors++;
}

static void run_settings_probe(void)
{
    // The sweep has just erased the settings slots, so this starts from genuinely blank flash -
    // the new-device path, not an overwrite.
    pod_settings_init();

    pod_settings_set_brightness(PROBE_BRIGHTNESS);
    pod_settings_set_dim_brightness(PROBE_DIM_BRIGHTNESS);
    pod_settings_set_idle_dim_timeout_s(PROBE_IDLE_TIMEOUT_S);
    pod_settings_set_orientation(PROBE_ORIENTATION);
    pod_settings_set_language_id(PROBE_LANGUAGE_ID);
    pod_settings_set_theme_id(PROBE_THEME_ID);

    if (!pod_settings_commit())
    {
        note_error(0);
        return;
    }

    // Re-read from flash rather than trusting the in-RAM copy, which would prove nothing: reload
    // from scratch and check the values came back off the medium.
    pod_settings_init();
    const pod_settings_values_t *v = pod_settings();
    if (v->brightness != PROBE_BRIGHTNESS || v->dim_brightness != PROBE_DIM_BRIGHTNESS ||
        v->idle_dim_timeout_s != PROBE_IDLE_TIMEOUT_S || v->orientation != PROBE_ORIENTATION ||
        v->language_id != PROBE_LANGUAGE_ID || v->theme_id != PROBE_THEME_ID)
    {
        note_error(0);
    }

    // Whatever the outcome, the record is left on the device on purpose. A power cycle from here
    // is the only thing that proves persistence across a loss of power rather than merely across a
    // re-read, and no amount of firmware can perform that step for us.
}

void pod_flash_stress_init(void)
{
    s_phase = POD_FLASH_STRESS_WRITE;
    s_index = 0;
    s_errors = 0;
    s_first_bad_sector = 0;
    s_write_start_us = 0;
    s_ms_per_commit = 0;
}

void pod_flash_stress_step(void)
{
    switch (s_phase)
    {
    case POD_FLASH_STRESS_WRITE:
        // Started here rather than at init, so the clock measures commits and not however long
        // the link took to come up.
        if (s_index == 0)
        {
            s_write_start_us = time_us_64();
        }

        fill_sector_buffer(s_index);
        if (!pod_flash_raw_commit_sector(POD_FLASH_WRITABLE_FIRST + s_index * FLASH_SECTOR_SIZE,
                                         s_sector_buffer, FLASH_SECTOR_SIZE))
        {
            note_error(s_index);
        }
        s_index++;

        // A running mean, updated every sector, so the figure is readable from the first seconds
        // of the run instead of only at the end - and so a run abandoned half way still yields it.
        // Computed BEFORE the index is reset below, or the last sector's contribution is lost.
        s_ms_per_commit = (uint32_t)(((time_us_64() - s_write_start_us) / 1000u) / s_index);

        if (s_index >= SECTOR_COUNT)
        {
            s_index = 0;
            s_phase = POD_FLASH_STRESS_VERIFY;
        }
        break;

    case POD_FLASH_STRESS_VERIFY:
        if (!verify_sector(s_index))
        {
            note_error(s_index);
        }
        if (++s_index >= SECTOR_COUNT)
        {
            s_phase = POD_FLASH_STRESS_SETTINGS;
        }
        break;

    case POD_FLASH_STRESS_SETTINGS:
        run_settings_probe();
        s_phase = POD_FLASH_STRESS_DONE;
        break;

    case POD_FLASH_STRESS_DONE:
        return; // no __sev: let the loop go back to sleeping on real events
    }

    // Core 0's loop sleeps on __wfe() and is otherwise woken only by USB, a ring doorbell or the
    // 250 ms watchdog nudge - four iterations a second, which would stretch 2048 sectors into
    // hours and, worse, would mean the sweep only ran as fast as host traffic allowed. Signalling
    // an event keeps the loop turning under its own power, so the stress is genuinely continuous
    // and independent of whether anything is talking to us.
    __sev();
}

void pod_flash_stress_fill_diag(pod_diag_event_t *diag)
{
    diag->stress_phase = (uint8_t)s_phase;
    diag->stress_index = s_index;
    diag->stress_errors = s_errors;
    diag->stress_first_bad = s_first_bad_sector;
    diag->stress_total = SECTOR_COUNT;
    diag->stress_ms_per_commit = s_ms_per_commit;
}

#endif // POD_FLASH_STRESS
