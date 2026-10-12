#include "ui/input_tunables.h"

#include "hardware/sync.h"

#include "auris_protocol.h"

// Starts on the contract's defaults: Core 1 runs on them from its first tick, with nothing to wait
// for from Core 0.
static input_tunables_t s_values = {
    .tick_ms = AURIS_TUNABLE_TICK_MS_DEFAULT,
    .read_period_ms = AURIS_TUNABLE_READ_PERIOD_MS_DEFAULT,
    .move_cancel_px = AURIS_TUNABLE_MOVE_CANCEL_PX_DEFAULT,
    .arc_gap_tolerance_deg = AURIS_TUNABLE_ARC_GAP_TOLERANCE_DEG_DEFAULT,
    .arc_change_rate = AURIS_TUNABLE_ARC_CHANGE_RATE_DEFAULT,
    .contact_confirm_ms = AURIS_TUNABLE_CONTACT_CONFIRM_MS_DEFAULT,
    .slide_commit_pct = AURIS_TUNABLE_SLIDE_COMMIT_PCT_DEFAULT,
    .slide_fling_px_s = AURIS_TUNABLE_SLIDE_FLING_PX_S_DEFAULT,
    .slide_settle_px_s = AURIS_TUNABLE_SLIDE_SETTLE_PX_S_DEFAULT,
    .scroll_fling_min_px_s = AURIS_TUNABLE_SCROLL_FLING_MIN_PX_S_DEFAULT,
    .scroll_decel_px_s2 = AURIS_TUNABLE_SCROLL_DECEL_PX_S2_DEFAULT,
};

// The same seqlock as ipc/state_mailbox.c, for the same reasons: the writer is Core 0 and must never
// block, and only the newest set has any value.
static volatile uint32_t s_seq;
static input_tunables_t s_published;
static uint32_t s_taken_seq; // Core 1's

const input_tunables_t *input_tunables(void)
{
    return &s_values;
}

void input_tunables_publish(const input_tunables_t *values)
{
    s_seq++;
    __dmb();
    s_published = *values;
    __dmb();
    s_seq++;
}

bool input_tunables_take_update(void)
{
    // Unlocked first look: an unchanged sequence is the common case on every tick.
    if (s_seq == s_taken_seq)
    {
        return false;
    }
    for (;;)
    {
        const uint32_t before = s_seq;
        if (before & 1u)
        {
            continue; // a publish is in progress
        }
        __dmb();
        input_tunables_t copy = s_published;
        __dmb();
        if (s_seq == before)
        {
            s_values = copy;
            s_taken_seq = before;
            return true;
        }
    }
}
