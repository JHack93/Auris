#include "core1/interaction_sim.h"

#include <stdbool.h>

#include "pico/time.h"

#include "ipc/events.h"
#include "ipc/rings.h"
#include "watchdog.h"

// Test-only pacing — NOT a claim about the real touch coalescing rate, which is still an open
// product decision (Pod CLAUDE.md §5.3/§8). Just enough to exercise both bracket shapes
// (discrete toggle, coalesced drag) and prove the ring/doorbell/USB path end to end.
#define CYCLE_GAP_MS 3000
#define CONTINUOUS_STEP_MS 400
#define CONTINUOUS_STEPS 5
#define VOLUME_STEP_BP 800
#define TICK_MS 100

static void push_intent(pod_intent_kind_t kind, uint16_t value)
{
    pod_intent_event_t intent = {.kind = (uint8_t)kind, .value = value};
    (void)event_ring_push(&g_intent_ring, &intent);
}

static void run_discrete_bracket(uint8_t *last_muted)
{
    push_intent(POD_INTENT_CHANGE_START, 0);
    sleep_ms(100);

    uint8_t new_muted = (uint8_t)(*last_muted ? 0 : 1);
    push_intent(POD_INTENT_MUTE_DELTA, new_muted);
    *last_muted = new_muted;
    sleep_ms(100);

    push_intent(POD_INTENT_CHANGE_END, 0);
}

static void run_continuous_bracket(uint16_t *last_volume)
{
    push_intent(POD_INTENT_CHANGE_START, 0);
    sleep_ms(80);

    // Reverse direction near either end so the simulated drag doesn't pin at 0 or 10000 forever.
    int32_t direction = (*last_volume >= 8000) ? -1 : 1;
    for (int i = 0; i < CONTINUOUS_STEPS; i++)
    {
        int32_t next = (int32_t)*last_volume + direction * VOLUME_STEP_BP;
        if (next < 0)
        {
            next = 0;
        }
        if (next > 10000)
        {
            next = 10000;
        }
        *last_volume = (uint16_t)next;

        push_intent(POD_INTENT_VOLUME_DELTA, *last_volume);
        sleep_ms(CONTINUOUS_STEP_MS);
    }

    push_intent(POD_INTENT_CHANGE_END, 0);
}

void interaction_sim_core1_entry(void)
{
    // No LVGL yet (deferred) — this loop's own periodic tick stands in for LVGL's render tick,
    // the same already-accepted exception to "no periodic anything" (Pod CLAUDE.md §2.5/§4.3: a
    // clock driving a fake animation, not a re-query of external state). Because pacing is
    // handled by this tick rather than an interrupt-driven wake, this core deliberately does not
    // arm the state ring's doorbell IRQ (unlike Core 0's intent ring, ipc/event_ring.h) — it
    // just drains whatever snapshots are waiting on every tick, which is correct regardless of
    // whether the doorbell IRQ was ever serviced.

    uint16_t last_volume = 5000; // sane default until the first Service-confirmed snapshot arrives
    uint8_t last_muted = 0;
    uint8_t link_active = 0;
    bool discrete_turn = true;

    absolute_time_t next_cycle = make_timeout_time_ms(CYCLE_GAP_MS);

    while (true)
    {
        pod_watchdog_pet_core1();

        pod_render_state_event_t snapshot;
        while (event_ring_pop(&g_state_ring, &snapshot))
        {
            last_volume = snapshot.volume;
            last_muted = snapshot.muted;
            link_active = snapshot.link_active;
        }

        if (link_active && absolute_time_diff_us(get_absolute_time(), next_cycle) <= 0)
        {
            if (discrete_turn)
            {
                run_discrete_bracket(&last_muted);
            }
            else
            {
                run_continuous_bracket(&last_volume);
            }
            discrete_turn = !discrete_turn;
            next_cycle = make_timeout_time_ms(CYCLE_GAP_MS);
        }

        sleep_ms(TICK_MS);
    }
}
