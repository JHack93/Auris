#include "ui/input_tunables.h"

// Defaults are the values arrived at on hardware 2026-09-20, not guesses. The two that moved
// furthest, and why, since a number with no story behind it is the kind that gets "tidied" later:
//
//   read_period_ms 30 -> 5   At 30 ms roughly half of quick taps never reached LVGL at all: both
//                            of a tap's interrupts collapsed into one flag, and the single read
//                            that followed asked the controller "is anything touching?" after the
//                            finger had gone. Slow taps always worked, which is what gave it away.
//   move_cancel_px 24 -> 40  1.8 mm is tighter than a real finger holds still.
#define DEFAULT_TICK_MS 2
#define DEFAULT_READ_PERIOD_MS 5
#define DEFAULT_MOVE_CANCEL_PX 40
#define DEFAULT_ARC_GAP_TOLERANCE_DEG 12
#define DEFAULT_ARC_CHANGE_RATE 3600
#define DEFAULT_CONTACT_CONFIRM_MS 100

static input_tunables_t s_values = {
    .tick_ms = DEFAULT_TICK_MS,
    .read_period_ms = DEFAULT_READ_PERIOD_MS,
    .move_cancel_px = DEFAULT_MOVE_CANCEL_PX,
    .arc_gap_tolerance_deg = DEFAULT_ARC_GAP_TOLERANCE_DEG,
    .arc_change_rate = DEFAULT_ARC_CHANGE_RATE,
    .contact_confirm_ms = DEFAULT_CONTACT_CONFIRM_MS,
};

static uint16_t clamp(uint16_t value, uint16_t lo, uint16_t hi)
{
    if (value < lo)
    {
        return lo;
    }
    if (value > hi)
    {
        return hi;
    }
    return value;
}

const input_tunables_t *input_tunables(void)
{
    return &s_values;
}

// The floor of 1 ms is not politeness: a 0 would turn Core 1's loop into a busy spin that never
// sleeps, starving nothing in particular but burning the core for no gain. The ceiling keeps the
// loop faster than any sane read period.
uint16_t input_tunables_set_tick_ms(uint16_t value)
{
    s_values.tick_ms = clamp(value, 1, 20);
    return s_values.tick_ms;
}

uint16_t input_tunables_set_read_period_ms(uint16_t value)
{
    s_values.read_period_ms = clamp(value, 1, 50);
    return s_values.read_period_ms;
}

// The floor is generous on purpose. A threshold near zero would cancel every tap, since a contact
// patch's reported centre always moves a little — leaving a mute button that can never be pressed
// and no obvious reason why.
uint16_t input_tunables_set_move_cancel_px(uint16_t value)
{
    s_values.move_cancel_px = clamp(value, 8, 200);
    return s_values.move_cancel_px;
}

// Capped below half the dead gap's 90 degrees: a tolerance wider than that would make the two ends
// overlap in the middle of the gap, so a press there would resolve to whichever test ran first.
uint16_t input_tunables_set_arc_gap_tolerance_deg(uint16_t value)
{
    s_values.arc_gap_tolerance_deg = clamp(value, 0, 44);
    return s_values.arc_gap_tolerance_deg;
}

uint16_t input_tunables_set_arc_change_rate(uint16_t value)
{
    s_values.arc_change_rate = clamp(value, 90, 20000);
    return s_values.arc_change_rate;
}

uint16_t input_tunables_set_contact_confirm_ms(uint16_t value)
{
    s_values.contact_confirm_ms = clamp(value, 20, 2000);
    return s_values.contact_confirm_ms;
}
