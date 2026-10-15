// Dual-liveness watchdog pet (docs/pod/03-multicore.md §3.4): RP2350 has one shared hardware watchdog,
// not one per core, so a naive pet from Core 0 alone would mask a Core 1 hang. Each core ticks
// its own liveness counter; the real hardware watchdog is only petted when both have advanced
// since the last check.
#pragma once

#include <stdbool.h>
#include <stdint.h>

#ifdef POD_DEV_TOOLS
#include "hardware/structs/watchdog.h"
#endif

// Where Core 0's main loop is, as a breadcrumb for the post-mortem of a watchdog reset (dev builds
// only, docs/pod/03-multicore.md §3.5). The watchdog sees only whether that loop still turns; when it
// stops, this says in which step. IDLE is the pet and the sleep between passes.
typedef enum
{
    POD_WD_STAGE_IDLE = 0,
    POD_WD_STAGE_USB,
    POD_WD_STAGE_PANEL,
    POD_WD_STAGE_LINK,
    POD_WD_STAGE_POWER,
    POD_WD_STAGE_SETTINGS,
    POD_WD_STAGE_TEMP,
    POD_WD_STAGE_COUNT,
} pod_wd_stage_t;

// Watchdog scratch registers survive a watchdog reset (not a power-on). 0 and 1 are free: the SDK
// and the boot ROM use 4-7, and the ROM's reboot parameters 2-3.
#define POD_WD_SCRATCH_STAGE 0
#define POD_WD_SCRATCH_CORE1_BEHIND 1

// Core 0, main loop only. One register write; compiled out of normal builds.
static inline void pod_watchdog_stage(pod_wd_stage_t stage)
{
#ifdef POD_DEV_TOOLS
    watchdog_hw->scratch[POD_WD_SCRATCH_STAGE] = (uint32_t)stage;
#else
    (void)stage;
#endif
}

// Core 0 only, once at boot (after multicore_launch_core1): arms the shared HW watchdog and a
// small periodic alarm that exists purely to guarantee Core 0 wakes often enough to check in,
// even when idle (no USB/doorbell traffic) — the same class of deliberate exception to "no
// periodic anything" as LVGL's render tick (docs/pod/02-usb-transport.md §2.5, docs/pod/04-display-rendering.md §4.3: a heartbeat clock, not a
// re-query of external state).
void pod_watchdog_start(void);

// Call once per Core 0 loop wake. Internally pets the real hardware watchdog only if Core 1's
// counter has also advanced since the last successful pet.
void pod_watchdog_pet_core0(void);

// Call once per Core 1 loop iteration.
void pod_watchdog_pet_core1(void);

// Core 1, around the dark state of a bus suspend (docs/pod/02-usb-transport.md §2.10): while parked,
// Core 1 sleeps until an event and owes no beats, and the pet asks only Core 0 for its own. Leaving
// counts as a beat, so the next check after the wake does not find Core 1 behind.
void pod_watchdog_core1_parked(bool parked);
