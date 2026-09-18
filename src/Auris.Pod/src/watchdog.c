#include "watchdog.h"

#include <stdint.h>

#include "hardware/watchdog.h"
#include "pico/time.h"

#define POD_WATCHDOG_TIMEOUT_MS 3000
#define POD_WATCHDOG_NUDGE_MS 500

static volatile uint32_t s_core0_beats = 0;
static volatile uint32_t s_core1_beats = 0;
static uint32_t s_core0_last_seen = 0;
static uint32_t s_core1_last_seen = 0;
static repeating_timer_t s_nudge_timer;

// The callback body does nothing — the timer firing at all is what matters: it's an enabled
// IRQ, so it wakes Core 0's __wfe() sleep even when nothing else has happened.
static bool nudge_callback(repeating_timer_t *rt)
{
    (void)rt;
    return true; // keep repeating
}

void pod_watchdog_start(void)
{
    watchdog_enable(POD_WATCHDOG_TIMEOUT_MS, /* pause_on_debug */ true);
    add_repeating_timer_ms(-POD_WATCHDOG_NUDGE_MS, nudge_callback, NULL, &s_nudge_timer);
}

void pod_watchdog_pet_core0(void)
{
    s_core0_beats++;
    if (s_core0_beats != s_core0_last_seen && s_core1_beats != s_core1_last_seen)
    {
        s_core0_last_seen = s_core0_beats;
        s_core1_last_seen = s_core1_beats;
        watchdog_update();
    }
}

void pod_watchdog_pet_core1(void)
{
    s_core1_beats++;
}
