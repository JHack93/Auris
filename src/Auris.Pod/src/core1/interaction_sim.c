#include "core1/interaction_sim.h"

#include <stdbool.h>

#include "pico/time.h"

#include "ipc/events.h"
#include "ipc/rings.h"
#include "ipc/state_mailbox.h"
#include "watchdog.h"

// Test-only pacing — NOT a claim about the real touch coalescing rate, which is still an open
// product decision (Pod CLAUDE.md §5.3/§8). Just enough to exercise both bracket shapes
// (discrete toggle, coalesced drag) and prove the ring/doorbell/USB path end to end.
// Kept *above* the 2000 ms resync wait (§2.7) so an unanswered ChangeEnd actually reaches that
// deadline and the Pod asks. Dropping it below 2000 is how the opposite path was tested — a new
// ChangeStart cancelling a still-pending request — confirmed on hardware 2026-09-19 at 1000.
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

// An injected SetVolume/SetMute (src/Auris.Service/CLAUDE.md §16.1) replayed as though the user
// had tapped or dragged: one discrete bracket around the requested value. It takes the same
// path a real gesture will, so the value it carries is provisional until Service confirms it —
// nothing here writes a mirror.
static void run_injected_bracket(pod_intent_kind_t kind, uint16_t value)
{
    push_intent(POD_INTENT_CHANGE_START, 0);
    sleep_ms(100);
    push_intent(kind, value);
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
        // Turn around ON the boundary rather than clamping to it. Clamping emitted the same
        // value twice when a bracket reached full scale mid-drag (observed on hardware
        // 2026-09-19, starting from 7000: ... 9400, 10000, 10000), and a delta that carries no
        // change is a frame Service has to decode and discard. Real touch coalescing would not
        // produce one, so neither should the stand-in for it.
        int32_t next = (int32_t)*last_volume + direction * VOLUME_STEP_BP;
        if (next < 0 || next > 10000)
        {
            direction = -direction;
            next = (int32_t)*last_volume + direction * VOLUME_STEP_BP;
        }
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
    uint8_t controllable = 0;
    bool discrete_turn = true;

    absolute_time_t next_cycle = make_timeout_time_ms(CYCLE_GAP_MS);

    while (true)
    {
        pod_watchdog_pet_core1();

        // Latest-wins, read whole every tick: there is no queue to fall behind on, so a burst of
        // StateSync messages can never leave this holding a stale value (ipc/state_mailbox.h).
        pod_render_state_event_t snapshot;
        pod_state_mailbox_read(&snapshot);
        last_volume = snapshot.volume;
        last_muted = snapshot.muted;
        controllable = snapshot.controllable;

        // Injections run inline rather than deferred, so one can never interleave with a bracket
        // already in progress: brackets here are synchronous, so by the time this runs the
        // previous one has closed. That is the same constraint a real finger has — a second
        // gesture cannot begin before the first ends — and it keeps the outbound frame sequence
        // well-formed, which is what Service's bracket state machine relies on.
        pod_inject_event_t inject;
        while (controllable && event_ring_pop(&g_inject_ring, &inject))
        {
            if ((pod_inject_kind_t)inject.kind == POD_INJECT_VOLUME)
            {
                last_volume = inject.value;
                run_injected_bracket(POD_INTENT_VOLUME_DELTA, inject.value);
            }
            else
            {
                last_muted = (uint8_t)inject.value;
                run_injected_bracket(POD_INTENT_MUTE_DELTA, inject.value);
            }
            next_cycle = make_timeout_time_ms(CYCLE_GAP_MS);
        }

        // Gated on *controllable*, not merely on the link being up: an orphaned Pod, one whose
        // audio endpoint is absent, or one that Service hasn't yet told where it stands, has no
        // live counterpart for user intent to act on, so it must not emit any
        // (src/Auris.Service/CLAUDE.md §6.2's PairedAudioUnavailable row, §6.5).
        if (controllable && absolute_time_diff_us(get_absolute_time(), next_cycle) <= 0)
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
