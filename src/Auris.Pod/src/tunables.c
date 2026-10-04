#include "tunables.h"

// Defaults — what to do until something sets these, not independent choices.
//
// The resync wait defaults to a notch above Service's own default change-timeout-ms (1500 ms).
// That is the only place that number appears here, as the origin of a default rather than as a
// value the Pod tracks: see the header for why the Pod must not hold a copy of it.
//
// The stall timeout is the Pod's alone: long enough that no plausible host-side scheduling
// hiccup trips it, short enough that the next interaction after Service dies is visibly answered
// rather than silently lost.
// The grace is short because it is only ever waited out after the prompting frame was delivered,
// where the answer was measured at ~1 ms. It was 250 ms until 2026-09-25, when one sound card
// proved slower than the rest to report a change (visible even from Windows' own mixer), and the
// Pod flashed "unanswered" briefly on it. 400 ms clears that card; both phases wait it out, so the
// verdict lands about 0.8 s after a gesture — still well short of several seconds (docs/pod/02-usb-transport.md §2.8).
#define DEFAULT_RESYNC_TIMEOUT_MS 2000
#define DEFAULT_SERVICE_STALL_TIMEOUT_MS 1000
#define DEFAULT_RESYNC_GRACE_MS 400

// Clamp bounds, not validation. A value from off-device that lands outside these says the sender
// is confused; the Pod picks the nearest workable value and carries on, because the alternative
// to a sane timeout is no timeout at all.
#define MIN_TIMEOUT_MS 200
#define MAX_TIMEOUT_MS 10000

static pod_tunables_t s_tunables;

static uint16_t clamp_timeout(uint16_t value)
{
    if (value < MIN_TIMEOUT_MS)
    {
        return MIN_TIMEOUT_MS;
    }
    if (value > MAX_TIMEOUT_MS)
    {
        return MAX_TIMEOUT_MS;
    }
    return value;
}

void pod_tunables_init(void)
{
    s_tunables.resync_timeout_ms = DEFAULT_RESYNC_TIMEOUT_MS;
    s_tunables.service_stall_timeout_ms = DEFAULT_SERVICE_STALL_TIMEOUT_MS;
    s_tunables.resync_grace_ms = DEFAULT_RESYNC_GRACE_MS;
}

const pod_tunables_t *pod_tunables(void)
{
    return &s_tunables;
}

uint16_t pod_tunables_set_resync_timeout_ms(uint16_t value)
{
    s_tunables.resync_timeout_ms = clamp_timeout(value);
    return s_tunables.resync_timeout_ms;
}

uint16_t pod_tunables_set_service_stall_timeout_ms(uint16_t value)
{
    s_tunables.service_stall_timeout_ms = clamp_timeout(value);
    return s_tunables.service_stall_timeout_ms;
}

uint16_t pod_tunables_set_resync_grace_ms(uint16_t value)
{
    s_tunables.resync_grace_ms = clamp_timeout(value);
    return s_tunables.resync_grace_ms;
}
