#include "core1/core1_main.h"

#include <stdbool.h>

#include "pico/time.h"

#include "ipc/events.h"
#include "ipc/rings.h"
#include "ipc/state_mailbox.h"
#include "storage/flash_raw.h"
#include "ui/debug_screen.h"
#include "watchdog.h"

// Core 1's loop, waiting for the UI that will live in it.
//
// Until 2026-09-19 this file held a self-driving interaction simulator: it produced brackets on a
// timer so the USB, multicore and protocol layers could be exercised end to end before any input
// existed. That worked — the whole duplex campaign ran on it (docs/clipboard/pod-duplex-test-plan.md)
// — and it is now removed, because the thing it stood in for is what goes here next, and a fake
// gesture source competing with a real one would be worse than no gesture source at all.
//
// What is deliberately kept is everything that is NOT the simulation:
//   - the screen, ticked at a fixed rate (§4.9);
//   - the liveness beat, which the shared watchdog needs from both cores (§3.4);
//   - the injection drain, which is decided protocol behaviour and not test scaffolding (§2.7).
//
// What is gone with it: the gesture cycle, the artificial pacing constants, and POD_LOAD_TEST.
//
// One property of the removed code the UI must reproduce, because it was learned the hard way on
// hardware: a gesture cannot be a routine that blocks for its duration. The simulator's drags were
// synchronous sleeps, and a 4.9 s one rebooted the Pod — the watchdog cannot distinguish a core
// asleep inside a long routine from a wedged one (§3.4). Real LVGL and touch handling are
// event-shaped and carry gesture state ACROSS loop iterations, which satisfies this by
// construction, but anything that blocks must still beat while it runs.
#define TICK_MS 10

static void push_intent(pod_intent_kind_t kind, uint16_t value)
{
    pod_intent_event_t intent = {.kind = (uint8_t)kind, .value = value};
    (void)event_ring_push(&g_intent_ring, &intent);
}

// An injected SetVolume/SetMute (src/Auris.Service/CLAUDE.md §16.1) is replayed as a real, complete
// bracket rather than written into the mirror: it takes the same path a user's gesture will, so the
// value it carries stays provisional until Service confirms it (§2.7, root §5.1).
//
// Emitted back-to-back, with none of the simulator's pauses. Those existed to look like a finger;
// nothing in the protocol wants them, and their absence removes the last blocking sleep from this
// core. When the UI arrives it may want to animate an injection instead — that is a UI decision,
// and this stays correct meanwhile.
static void replay_injection(pod_intent_kind_t kind, uint16_t value)
{
    push_intent(POD_INTENT_CHANGE_START, 0);
    push_intent(kind, value);
    push_intent(POD_INTENT_CHANGE_END, 0);
}

void core1_main_entry(void)
{
    // Makes this core lockable, so Core 0 can park it for the duration of a flash write. Without
    // it flash_safe_execute has no way to know what this core is doing and refuses to write at
    // all, which would surface as settings that silently never persist rather than as a fault.
    //
    // First, before the panel: a core that is not yet lockable is a core Core 0 cannot write
    // flash around, and panel bring-up below blocks for ~440 ms.
    (void)pod_flash_raw_core1_init();

    // The panel comes up first: everything after this line is more informative with a screen than
    // without one, including the boot itself. Bring-up blocks for ~440 ms of panel resets, so it is
    // handed the heartbeat directly — §3.4's rule applied where it bites (see display/co5300.h).
    debug_screen_init(pod_watchdog_pet_core1);

    while (true)
    {
        pod_watchdog_pet_core1();
        debug_screen_tick();

        // Latest-wins, read whole every tick: no queue to fall behind on, so no burst of StateSync
        // messages can leave this holding a stale value (ipc/state_mailbox.h).
        pod_render_state_event_t snapshot;
        pod_state_mailbox_read(&snapshot);

        // Gated on *controllable*, not merely on the link being up: an orphaned Pod, one whose
        // audio endpoint is absent, or one Service has not yet told where it stands, has no live
        // counterpart for intent to act on and must not emit any
        // (src/Auris.Service/CLAUDE.md §6.2's PairedAudioUnavailable row, §6.5).
        //
        // Drained every tick regardless of what the UI is doing. This ring is the one structure
        // whose consumer could plausibly fall behind its producer — the host can push injections as
        // fast as the 1 ms Interrupt OUT allows, while this core runs at its own pace — so a UI
        // that becomes slow must not also become the reason events are lost (§3.5).
        pod_inject_event_t inject;
        while (snapshot.controllable && event_ring_pop(&g_inject_ring, &inject))
        {
            replay_injection((pod_inject_kind_t)inject.kind == POD_INJECT_VOLUME ? POD_INTENT_VOLUME_DELTA
                                                                                 : POD_INTENT_MUTE_DELTA,
                             inject.value);
        }

        sleep_ms(TICK_MS);
    }
}
