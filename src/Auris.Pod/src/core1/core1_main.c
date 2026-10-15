#include "core1/core1_main.h"

#include <stdbool.h>

#include "hardware/sync.h"
#include "pico/time.h"

#include "ipc/events.h"
#include "ipc/rings.h"
#include "ipc/state_mailbox.h"
#include "pod_power.h"
#include "pod_settings.h"
#include "pod_state.h" // pod_link_state_t — the snapshot carries it as a plain uint8_t
#include "storage/flash_raw.h"
#include "ui/i18n.h"
#include "ui/input_tunables.h"
#include "ui/lv_port.h"
#include "ui/main_screen.h"
#include "ui/render_bench.h"
#include "ui/settings_panel.h"
#include "ui/updating_screen.h"
#include "watchdog.h"

// Core 1's loop, waiting for the UI that will live in it.
//
// Until 2026-09-19 this file held a self-driving interaction simulator: it produced brackets on a
// timer so the USB, multicore and protocol layers could be exercised end to end before any input
// existed. That worked — the whole duplex campaign ran on it (docs/pod/02-usb-transport.md §2.9)
// — and it is now removed, because the thing it stood in for is what goes here next, and a fake
// gesture source competing with a real one would be worse than no gesture source at all.
//
// What is deliberately kept is everything that is NOT the simulation:
//   - the screen, ticked at a fixed rate (docs/pod/04-display-rendering.md §4.9);
//   - the liveness beat, which the shared watchdog needs from both cores (docs/pod/03-multicore.md §3.4);
//   - the injection drain, which is decided protocol behaviour and not test scaffolding (docs/pod/02-usb-transport.md §2.7).
//
// What is gone with it: the gesture cycle, the artificial pacing constants, and POD_LOAD_TEST.
//
// One property of the removed code the UI must reproduce, because it was learned the hard way on
// hardware: a gesture cannot be a routine that blocks for its duration. The simulator's drags were
// synchronous sleeps, and a 4.9 s one rebooted the Pod — the watchdog cannot distinguish a core
// asleep inside a long routine from a wedged one (docs/pod/03-multicore.md §3.4). Real LVGL and touch handling are
// event-shaped and carry gesture state ACROSS loop iterations, which satisfies this by
// construction, but anything that blocks must still beat while it runs.
// The loop period is a tunable (ui/input_tunables.h), 2 ms by default, down from 10 on 2026-09-20.
// LVGL cannot read its input device more often than lv_timer_handler runs, so it is the ceiling on
// input sampling however the read period is set — at 5 ms a 5 ms read period would land as
// "sometimes 10", the same beat-frequency problem that made quick taps unreliable at 30 ms.
// Keeping the loop well under the read period leaves the read period in charge of the rate.
//
// It costs almost nothing: a tick with nothing invalidated walks an empty timer list and returns
// (docs/pod/04-display-rendering.md §4.2), and the touch read behind it drives no I2C unless the controller has raised its
// interrupt (docs/pod/05-touch-interaction.md §5.1). This is the sampling rate, not a rendering rate — LVGL still repaints on its
// own LV_DISP_DEF_REFR_PERIOD.

static void push_intent(pod_intent_kind_t kind, uint16_t value)
{
    pod_intent_event_t intent = {.kind = (uint8_t)kind, .value = value};
    (void)event_ring_push(&g_intent_ring, &intent);
}

// An injected SetVolume/SetMute (docs/service/16-pod-protocol.md §16.1) is replayed as a real, complete
// bracket rather than written into the mirror: it takes the same path a user's gesture will, so the
// value it carries stays provisional until Service confirms it (docs/pod/02-usb-transport.md §2.7, docs/root/05-interoperability.md §5.1).
//
// Emitted back-to-back, with none of the simulator's pauses. Those existed to look like a finger;
// nothing in the protocol wants them, and their absence removes the last blocking sleep from this
// core. When the UI arrives it may want to animate an injection instead — that is a UI decision,
// and this stays correct meanwhile.
static void replay_injection(pod_intent_kind_t kind, uint16_t value)
{
    push_intent(POD_INTENT_CHANGE_START, kind == POD_INTENT_VOLUME_DELTA ? POD_BRACKET_VOLUME : POD_BRACKET_MUTE);
    push_intent(kind, value);
    push_intent(POD_INTENT_CHANGE_END, 0);
}

// The host is asleep (a bus suspend, docs/pod/02-usb-transport.md §2.10): the Pod goes dark —
// touch and panel off, LVGL not ticked — and this core sleeps until an event, owing the watchdog no
// beats, while Core 0 lowers the clock. Each state publish wakes it (ipc/state_mailbox.c); it comes
// back once one says the bus is up again, by which time Core 0 has restored the clock. Touching the
// Pod does nothing meanwhile: it never asks the host for a remote wakeup (user, 2026-10-12).
//
// The loader's request is the other way out: it needs a live host, so it can only follow a resume,
// but the check costs nothing.
static void stay_dark(void)
{
    lv_port_power_off();
    pod_power_set_core1_dark(true);
    pod_watchdog_core1_parked(true);

    pod_render_state_event_t snapshot;
    do
    {
        __wfe();
        pod_state_mailbox_read(&snapshot);
    } while (snapshot.bus_suspended && (pod_link_state_t)snapshot.link_state != POD_LINK_UPDATING);

    pod_watchdog_core1_parked(false);
    pod_power_set_core1_dark(false);
    lv_port_power_on();
}

// Never returns: Core 0 reboots the chip into the loader.
static void wait_for_loader(void)
{
    updating_screen_show();

    // The ring is drained on every Core 0 poll, so a full one empties soon; retried rather than
    // dropped, because without this event the Pod would sit on the updating screen until reset.
    bool reported = false;
    while (true)
    {
        pod_watchdog_pet_core1();
        if (!reported)
        {
            pod_intent_event_t ready = {.kind = (uint8_t)POD_INTENT_LOADER_READY, .value = 0};
            reported = event_ring_push(&g_intent_ring, &ready);
        }
        sleep_ms(input_tunables()->tick_ms);
    }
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
    // handed the heartbeat directly — docs/pod/03-multicore.md §3.4's rule applied where it bites (see display/co5300.h).
    lv_port_init(pod_watchdog_pet_core1);
    // Before any screen draws a word. An unknown stored id falls back to English (ui/i18n.h).
    i18n_set_language(pod_settings()->language_id);
    main_screen_show();
    // After the main screen, so its disc lies above it on LVGL's top layer.
    settings_panel_init();

    while (true)
    {
        pod_watchdog_pet_core1();
#ifdef POD_DEV_TOOLS
        // At most one measured frame per iteration, so a run never holds the loop longer than a
        // frame (docs/pod/03-multicore.md §3.4). A no-op unless a run was started from the settings panel.
        render_bench_step();
#endif
        lv_port_tick();

        // A tunables set Core 0 adopted from a Bulk transfer (ui/input_tunables.h). Taken here,
        // between ticks, and pushed into the values LVGL holds itself.
        if (input_tunables_take_update())
        {
            main_screen_apply_tunables();
            lv_port_apply_input_tunables();
        }

        // Latest-wins, read whole every tick: no queue to fall behind on, so no burst of StateSync
        // messages can leave this holding a stale value (ipc/state_mailbox.h).
        pod_render_state_event_t snapshot;
        pod_state_mailbox_read(&snapshot);

        // Service asked for the loader (docs/pod/10-firmware-update.md §10.2). The updating screen goes up, and from the
        // moment it is on the panel this core only beats: no LVGL, so no touch is read and no band
        // is mid-transfer when Core 0 reboots. The ack and the reboot are Core 0's.
        if ((pod_link_state_t)snapshot.link_state == POD_LINK_UPDATING)
        {
            wait_for_loader();
        }

        if (snapshot.bus_suspended)
        {
            stay_dark();
            continue;
        }

        main_screen_apply_state(&snapshot);

        // Gated on *controllable*, not merely on the link being up: an orphaned Pod, one whose
        // audio endpoint is absent, or one Service has not yet told where it stands, has no live
        // counterpart for intent to act on and must not emit any
        // (docs/service/06-entity-lifecycle.md §6.2's PairedAudioUnavailable row, §6.5).
        //
        // Drained every tick regardless of what the UI is doing. This ring is the one structure
        // whose consumer could plausibly fall behind its producer — the host can push injections as
        // fast as the 1 ms Interrupt OUT allows, while this core runs at its own pace — so a UI
        // that becomes slow must not also become the reason events are lost (docs/pod/03-multicore.md §3.5).
        //
        // Popped only while its whole bracket fits in the intent ring: each injection expands to
        // three intents, so a burst drained in one go could fill the ring and cut a bracket in half.
        // One that does not fit stays in its own ring and replays on a later tick.
        pod_inject_event_t inject;
        while (snapshot.controllable && pod_intent_ring_has_room(3) && event_ring_pop(&g_inject_ring, &inject))
        {
            replay_injection((pod_inject_kind_t)inject.kind == POD_INJECT_VOLUME ? POD_INTENT_VOLUME_DELTA
                                                                                 : POD_INTENT_MUTE_DELTA,
                             inject.value);
        }

#ifdef POD_DEV_TOOLS
        // A benchmark run steps back to back: the tick's sleep would idle between its frames
        // (ui/lv_port.h, beside LV_PORT_BENCH_FRAME_MS, says why that skews them).
        if (render_bench_running())
        {
            continue;
        }
#endif
        sleep_ms(input_tunables()->tick_ms);
    }
}
