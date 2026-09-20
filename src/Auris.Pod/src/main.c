// Auris Pod firmware entry point â€” Core 0 = I/O (USB + protocol), Core 1 = render/interaction
// (Pod CLAUDE.md Â§3.2). Core 1 runs the debug screen and replays host
// injections (core1/core1_main.h); touch and LVGL are not written yet. The self-driving
// interaction simulator that stood in for them - long enough to verify the whole
// USB/multicore/protocol path end to end - was removed when the duplex campaign closed.

#include "hardware/sync.h"
#include "pico/multicore.h"
#include "tusb.h"

#include "control_link.h"
#include "core1/core1_main.h"
#include "ipc/rings.h"
#include "pod_settings.h"
#include "pod_state.h"
#include "storage/flash_stress.h"
#include "tunables.h"
#include "watchdog.h"

static pod_state_t g_pod_state;

#if POD_FLASH_STRESS
// Latched once the link first comes up; see the gate in the main loop.
static bool s_stress_armed;
#endif

int main(void)
{
    pod_tunables_init();

    // Before Core 1 launches, because the display is Core 1's and brightness is decided here.
    // Loading is a plain XIP read with none of a write's hazards (storage/settings_store.c), so
    // being this early costs nothing and asks nothing of the other core.
    pod_settings_init();

    pod_rings_init();
    pod_state_init(&g_pod_state);

    // Core 1 (render/interaction) up first, per the boot order in Pod CLAUDE.md Â§3.4.
    multicore_launch_core1(core1_main_entry);

    // Before tud_init(): inbound frames are delivered as transfers complete, and the first one
    // (Service's HandshakeRequest) can arrive as soon as enumeration finishes.
    control_link_init(&g_pod_state);

    tusb_rhport_init_t dev_init = {
        .role = TUSB_ROLE_DEVICE,
        .speed = TUSB_SPEED_AUTO,
    };
    tusb_init(BOARD_TUD_RHPORT, &dev_init);

    // NVIC is per-core: this must run on Core 0, since Core 0 is the intent ring's consumer.
    event_ring_arm_consumer(&g_intent_ring);
    pod_watchdog_start();

    // So Core 1 has a first snapshot to read even before any Service traffic arrives.
    pod_state_publish(&g_pod_state);

#if POD_FLASH_STRESS
    // TEMPORARY (storage/flash_stress.h). This only PREPARES the sweep; it does not start it.
    // Stepping is gated on the link coming up - see the main loop below for why that matters.
    pod_flash_stress_init();
#endif

    // Genuinely interrupt-driven, not a copy-pasted tud_task()-in-a-tight-loop (Pod CLAUDE.md
    // Â§2.5): sleep until the USB IRQ, the intent ring's doorbell IRQ, or the watchdog nudge
    // alarm wakes this core, then service whatever's actually pending.
    while (true)
    {
        __wfe();
        tud_task();
        control_link_poll(&g_pod_state);
#if POD_FLASH_STRESS
        // Deliberately AFTER the USB work in the same iteration: each pass services the link and
        // then parks the other core for an erase, which is the interleaving the test is trying to
        // break. One sector per pass, never a loop (§3.4).
        //
        // Gated on the link being ACTIVE, and LATCHED once it has been. Starting at boot was a
        // real mistake, found on hardware 2026-09-20: the sweep began before enumeration had
        // finished, and with an erase in every loop iteration - plus __sev() keeping the loop at
        // full tilt - tud_task() never got the run of control transfers enumeration needs. The
        // device simply never appeared to Windows. The finding is worth keeping (a flash write
        // during bring-up prevents bring-up, which constrains any future firmware-update flow),
        // but it is not what this test is for.
        //
        // Gating here is also the more faithful test: a real settings write happens in an
        // established session, never during enumeration. The latch means a link that drops
        // mid-sweep - plausibly BECAUSE of the freezes, which is exactly what we want to observe -
        // does not silently pause the run half way and leave it looking finished.
        if (s_stress_armed || g_pod_state.link_state == POD_LINK_ACTIVE)
        {
            s_stress_armed = true;
            pod_flash_stress_step();
        }
#endif
        pod_watchdog_pet_core0();
    }
}

