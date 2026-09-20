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

// Enough saves to wrap the journal's region more than twice (§9.5: 16 slots x 16 sectors = 256).
// One save proves nothing about a journal - the two paths most likely to be wrong are the erase
// when a save lands on the first slot of a sector, and the wrap from the last slot back to the
// first, and neither is reachable without crossing them repeatedly. At ~1-3 ms for fifteen saves
// in sixteen and ~54 ms for the sixteenth, the whole phase costs a couple of seconds.
#define SETTINGS_SAVE_COUNT 600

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

// One save, with values unique to this iteration, then a reload from flash to check they came
// back. The uniqueness is the point: a journal that returned a STALE record - picked the wrong
// slot, mis-read the sequence, failed to notice the newest write - would still return something
// self-consistent and valid. Only a value that could not have come from any other iteration
// catches that.
//
// Note this runs AFTER the sweep, so the settings region is full of the sweep's pattern rather
// than erased. That is a better starting state than blank flash, not a worse one: it means the
// first save of each sector genuinely has to erase before it can program, which is exactly the
// path being tested.
static void run_settings_probe(uint32_t iteration)
{
    const uint8_t brightness = (uint8_t)(5u + (iteration % 96u));   // 5..100, inside the clamp
    const uint8_t dim = (uint8_t)(iteration % 101u);                // 0..100
    const uint16_t timeout = (uint16_t)iteration;                   // unique per iteration
    const uint8_t orientation = (uint8_t)(iteration % 4u);
    const uint8_t language = (uint8_t)(iteration % 251u);
    const uint8_t theme = (uint8_t)(iteration % 13u);

    pod_settings_set_brightness(brightness);
    pod_settings_set_dim_brightness(dim);
    pod_settings_set_idle_dim_timeout_s(timeout);
    pod_settings_set_orientation(orientation);
    pod_settings_set_language_id(language);
    pod_settings_set_theme_id(theme);

    if (!pod_settings_commit())
    {
        note_error(iteration);
        return;
    }

    // Reload from scratch rather than trusting the in-RAM copy, which would prove nothing. This
    // re-runs the whole boot path - scan every slot, pick the highest valid sequence - so it also
    // exercises the scan against a region that is progressively filling up.
    pod_settings_init();
    const pod_settings_values_t *v = pod_settings();
    if (v->brightness != brightness || v->dim_brightness != dim || v->idle_dim_timeout_s != timeout ||
        v->orientation != orientation || v->language_id != language || v->theme_id != theme)
    {
        note_error(iteration);
    }

    // The last iteration's record is left on the device on purpose. A power cycle from here is the
    // only thing that proves persistence across a loss of power rather than merely across a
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
            s_index = 0;
            s_phase = POD_FLASH_STRESS_SETTINGS;
        }
        break;

    case POD_FLASH_STRESS_SETTINGS:
        if (s_index == 0)
        {
            // Load once before the first save, so the store's in-RAM bookkeeping starts from
            // whatever is actually on the medium - here, the sweep's pattern, which contains no
            // valid record, so this is the new-device path.
            pod_settings_init();
        }
        // One save per step, like the sweep: a loop of 600 here would be a single routine
        // blocking for seconds, which is the exact shape §3.4 says a core must never take.
        run_settings_probe(s_index);
        if (++s_index >= SETTINGS_SAVE_COUNT)
        {
            s_phase = POD_FLASH_STRESS_DONE;
        }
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
