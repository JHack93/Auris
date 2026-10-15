#include "watchdog.h"

#include <stdint.h>

#include "hardware/watchdog.h"
#include "pico/time.h"

// Both values are derived, not picked. A watchdog window should be set by the longest LEGITIMATE
// blocking operation plus margin; anything else is a guess dressed as a safety value.
//
// Until 2026-09-20 this was 3000 ms, and there was nothing to derive it from: no path in the
// firmware legitimately blocked for more than a few milliseconds, so the number was only ever
// "high enough to stay out of the way" from bring-up.
//
// A flash sector erase changed that (storage/flash_raw.c). It is the one designed-in operation
// that parks a core, and the window has to clear it comfortably or every settings write becomes
// a watchdog hazard. From the other side, this is a physical control: 1.5 s of frozen panel is
// squarely "something is broken" rather than "it hiccuped", and since recovery costs a
// re-enumeration and Handshake anyway (docs/pod/03-multicore.md §3.4), tightening further buys less real responsiveness
// than it appears to.
//
// MEASURED ON HARDWARE 2026-09-20: one commit - erase, 16 page programs, and the cross-core
// lockout negotiation - averages 54 ms, over 2048 consecutive commits. Zero watchdog reboots
// across the whole sweep. The window was chosen from a remembered ~45 ms before that figure
// existed; the measurement confirms it rather than changing it.
//
// DO NOT tighten this on the strength of that 54 ms. It is a MEAN, and a watchdog is about the
// tail: one slow sector is all it takes, and the part's specified worst case is still in the
// hundreds of milliseconds. 1500 ms is justified because it clears that SPEC maximum ~3.75x, not
// because the average is small. Tightening needs a measured max-per-commit, which nothing
// records yet.
#define POD_WATCHDOG_TIMEOUT_MS 1500

// Not cosmetic, and the part worth defending regardless of the window above: the nudge exists
// only to wake Core 0's __wfe() so the pet happens when nothing else is going on. At 500 ms
// against a 1500 ms window that is three chances per window, and one late timer becomes a reboot
// with no fault behind it. 250 ms gives six, so it takes a sustained failure rather than an
// unlucky one. The callback does nothing but exist as an IRQ, so the higher rate costs nothing.
#define POD_WATCHDOG_NUDGE_MS 250

static volatile uint32_t s_core0_beats = 0;
static volatile uint32_t s_core1_beats = 0;
static uint32_t s_core0_last_seen = 0;
static uint32_t s_core1_last_seen = 0;
static volatile bool s_core1_parked = false;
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
    pod_watchdog_stage(POD_WD_STAGE_IDLE);
    const bool core1_ok = s_core1_parked || s_core1_beats != s_core1_last_seen;
#ifdef POD_DEV_TOOLS
    // The other half of the breadcrumb: a Core 0 that keeps passing here while this stays set is
    // a Core 1 hang. Often set for a pass or two in normal running (Core 0 wakes faster than Core 1
    // renders); only its value at the reset means anything.
    watchdog_hw->scratch[POD_WD_SCRATCH_CORE1_BEHIND] = core1_ok ? 0u : 1u;
#endif
    if (s_core0_beats != s_core0_last_seen && core1_ok)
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

// A parked Core 1 is asleep in __wfe() with the panel and touch off; waking it every few hundred ms
// only to beat would be polling (root CLAUDE.md §4.1). A hang there leaves the Pod dark until the
// next wake, where the beats resume and the watchdog covers it again.
void pod_watchdog_core1_parked(bool parked)
{
    s_core1_beats++;
    s_core1_parked = parked;
}
