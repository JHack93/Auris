#include "core1/interaction_sim.h"

#include <stdbool.h>

#include "pico/time.h"

#include "ipc/events.h"
#include "ipc/rings.h"
#include "ipc/state_mailbox.h"
#include "ui/debug_screen.h"
#include "watchdog.h"

// Test-only pacing — NOT a claim about the real touch coalescing rate, which is still an open
// product decision (Pod CLAUDE.md §5.3/§8). Just enough to exercise both bracket shapes
// (discrete toggle, coalesced drag) and prove the ring/doorbell/USB path end to end.
// Reaching a particular path deliberately means moving these, and which one to move is not
// obvious — both were got wrong once each on 2026-09-19:
//   - A new ChangeStart cancelling a pending ResyncRequest needs CYCLE_GAP_MS below the resync
//     wait (tested at 1000 against the 2000 ms wait of the time).
//   - The UNANSWERED force-close needs a LONG bracket open when the verdict lands. Lengthening
//     the drag does nothing on its own: the gap decides whether any bracket is open at all, and
//     because brackets alternate, the one following an unconfirmed ChangeEnd is the 200 ms
//     discrete one, which closed 2 ms before the verdict. It took gap 300 + 12 steps + pinning
//     discrete_turn to false to get there.
//
// POD_LOAD_TEST (CMake: -DPOD_LOAD_TEST=ON) swaps the whole set for Phase 5's sustained-load
// pacing. A separate build rather than a runtime switch on purpose: a runtime one would need a new
// control message, and the wire format is not something to extend for a test harness. The cost is
// that load and baseline are two binaries — the campaign has done that A/B before and the caveat is
// known (only this block differs between them).
//
// The numbers are chosen against the structures under test, not for speed as such: the drag is
// longer than the 16-entry intent ring and the 16-slot TX queue, so a single gesture can outrun
// both if anything drains slower than it fills; the gap is gone, so brackets are effectively
// back-to-back and Service's resync always lands inside the *next* one, exercising the echo filter
// continuously instead of once a cycle; and the step interval sits a few multiples above the 1 ms
// Interrupt endpoint rather than below it, so the queue is pressured by depth rather than by
// asking the endpoint for something it cannot do.
#ifdef POD_LOAD_TEST
#define CYCLE_GAP_MS 0
#define CONTINUOUS_STEP_MS 5
#define CONTINUOUS_STEPS 24
#define DISCRETE_STEP_MS 5
#define DRAG_SETTLE_MS 5
#define TICK_MS 10
#else
#define CYCLE_GAP_MS 3000
#define CONTINUOUS_STEP_MS 400
#define CONTINUOUS_STEPS 5
#define DISCRETE_STEP_MS 100
#define DRAG_SETTLE_MS 80
#define TICK_MS 100
#endif

#define VOLUME_STEP_BP 800

// Stands in for a user tapping the spinner while the Pod is in UNANSWERED (§2.8). Real retries
// are touch-driven with no timer at all; this is the simulator's way of producing touches, in
// the same place it produces simulated gestures. Slower than the gesture cycle because a person
// staring at a spinner does not tap it five times a second.
#define RETRY_TAP_MS 5000

// Sleeps while keeping Core 1's liveness counter advancing. A plain sleep_ms() inside a bracket
// is a trap: the shared watchdog (§3.4) only pets when BOTH cores have advanced since the last
// check, and it cannot tell a core asleep in a long synchronous routine from a wedged one. A
// 4.9 s drag built from plain sleeps rebooted the Pod mid-gesture on hardware 2026-09-19, about
// 3 s in — the watchdog working exactly as designed. A real Core 1 running LVGL beats
// continuously, so these synchronous sleeps are the simulator's artifact and the simulator
// carries the fix.
//
// The rule generalises past this file: any long-running synchronous work on either core must keep
// beating, or it is indistinguishable from a hang.
static void sim_sleep_ms(uint32_t ms)
{
    const uint32_t slice_ms = 50;
    while (ms > 0)
    {
        uint32_t chunk = ms < slice_ms ? ms : slice_ms;
        sleep_ms(chunk);
        pod_watchdog_pet_core1();

        // The screen is refreshed inside the gesture, not only between gestures. A bracket can
        // run for seconds, and it is when the interesting transitions happen — availability lost
        // mid-gesture, the force-close, a verdict landing on an open bracket. A screen that
        // froze for the duration would go blank exactly over the events it exists to show.
        debug_screen_tick();
        ms -= chunk;
    }
}

static void push_intent(pod_intent_kind_t kind, uint16_t value)
{
    pod_intent_event_t intent = {.kind = (uint8_t)kind, .value = value};
    (void)event_ring_push(&g_intent_ring, &intent);
}

static void run_discrete_bracket(uint8_t *last_muted)
{
    push_intent(POD_INTENT_CHANGE_START, 0);
    sim_sleep_ms(DISCRETE_STEP_MS);

    uint8_t new_muted = (uint8_t)(*last_muted ? 0 : 1);
    push_intent(POD_INTENT_MUTE_DELTA, new_muted);
    *last_muted = new_muted;
    sim_sleep_ms(DISCRETE_STEP_MS);

    push_intent(POD_INTENT_CHANGE_END, 0);
}

// An injected SetVolume/SetMute (src/Auris.Service/CLAUDE.md §16.1) replayed as though the user
// had tapped or dragged: one discrete bracket around the requested value. It takes the same
// path a real gesture will, so the value it carries is provisional until Service confirms it —
// nothing here writes a mirror.
static void run_injected_bracket(pod_intent_kind_t kind, uint16_t value)
{
    push_intent(POD_INTENT_CHANGE_START, 0);
    sim_sleep_ms(DISCRETE_STEP_MS);
    push_intent(kind, value);
    sim_sleep_ms(DISCRETE_STEP_MS);
    push_intent(POD_INTENT_CHANGE_END, 0);
}

static void run_continuous_bracket(uint16_t *last_volume)
{
    push_intent(POD_INTENT_CHANGE_START, 0);
    sim_sleep_ms(DRAG_SETTLE_MS);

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
        sim_sleep_ms(CONTINUOUS_STEP_MS);
    }

    push_intent(POD_INTENT_CHANGE_END, 0);
}

void interaction_sim_core1_entry(void)
{
    // The panel comes up first: everything below this line is more informative with a screen than
    // without one, including the boot itself. The bring-up blocks for ~440 ms of panel resets, so
    // it is handed the heartbeat directly — §3.4's rule, applied where it actually bites rather
    // than recalled later (see display/co5300.h).
    debug_screen_init(pod_watchdog_pet_core1);

    // Still no LVGL and no touch (deferred) — this loop's own periodic tick stands in for LVGL's render tick,
    // the same already-accepted exception to "no periodic anything" (Pod CLAUDE.md §2.5/§4.3: a
    // clock driving a fake animation, not a re-query of external state). Because pacing is
    // handled by this tick rather than an interrupt-driven wake, this core deliberately does not
    // arm the state ring's doorbell IRQ (unlike Core 0's intent ring, ipc/event_ring.h) — it
    // just drains whatever snapshots are waiting on every tick, which is correct regardless of
    // whether the doorbell IRQ was ever serviced.

    // The DISPLAYED value (§2.8): what a widget would be showing, and what the next gesture
    // starts from. It is not the mirror — it follows the mirror only when a new confirmation
    // arrives, and otherwise stays exactly where the last gesture left it. Holding it is what
    // stops the control snapping back to the confirmed value between ChangeEnd and the resync,
    // and then jumping forward again when that resync lands.
    uint16_t displayed_volume = 5000; // sane default until the first Service-confirmed snapshot
    uint8_t displayed_muted = 0;
    uint32_t last_confirm_seq = 0; // 0 never appears in a real publish, so the first one is adopted
    uint8_t controllable = 0;
    bool discrete_turn = true;

    absolute_time_t next_cycle = make_timeout_time_ms(CYCLE_GAP_MS);
    absolute_time_t next_retry_tap = make_timeout_time_ms(RETRY_TAP_MS);

    while (true)
    {
        pod_watchdog_pet_core1();
        debug_screen_tick();

        // Latest-wins, read whole every tick: there is no queue to fall behind on, so a burst of
        // StateSync messages can never leave this holding a stale value (ipc/state_mailbox.h).
        pod_render_state_event_t snapshot;
        pod_state_mailbox_read(&snapshot);
        controllable = snapshot.controllable;

        // Adopt values ONLY on a new confirmation. Every other publish — a link change, a
        // flags-only update mid-gesture, a trust-level change — must leave the displayed value
        // untouched, or the user's control would move for reasons that have nothing to do with
        // their audio state.
        if (snapshot.confirm_seq != last_confirm_seq)
        {
            last_confirm_seq = snapshot.confirm_seq;
            displayed_volume = snapshot.volume;
            displayed_muted = snapshot.muted;
        }

        // UNANSWERED: the real UI hides the controls and shows a spinner, because the Pod does
        // not know what the controls would be editing from. With no display in this build, the
        // equivalent is to stop producing gestures entirely and only tap for a retry.
        if ((pod_sync_state_t)snapshot.sync_state == POD_SYNC_UNANSWERED)
        {
            if (absolute_time_diff_us(get_absolute_time(), next_retry_tap) <= 0)
            {
                push_intent(POD_INTENT_RESYNC_REQUEST, 0);
                next_retry_tap = make_timeout_time_ms(RETRY_TAP_MS);
            }

            // Held off rather than left to fire the instant trust returns, so the first thing
            // after recovery is a clean idle gap instead of an immediate gesture.
            next_cycle = make_timeout_time_ms(CYCLE_GAP_MS);
            sleep_ms(TICK_MS);
            continue;
        }

        next_retry_tap = make_timeout_time_ms(RETRY_TAP_MS);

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
                displayed_volume = inject.value;
                run_injected_bracket(POD_INTENT_VOLUME_DELTA, inject.value);
            }
            else
            {
                displayed_muted = (uint8_t)inject.value;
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
            // Both step from the DISPLAYED value, not from the confirmed one — grabbing the
            // control again before an answer arrives moves it from where it graphically is.
            if (discrete_turn)
            {
                run_discrete_bracket(&displayed_muted);
            }
            else
            {
                run_continuous_bracket(&displayed_volume);
            }
            discrete_turn = !discrete_turn;
            next_cycle = make_timeout_time_ms(CYCLE_GAP_MS);
        }

        sleep_ms(TICK_MS);
    }
}
