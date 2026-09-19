// Auris Pod firmware entry point â€” Core 0 = I/O (USB + protocol), Core 1 = render/interaction
// (Pod CLAUDE.md Â§3.2). This first draft has no real display/touch/LVGL yet (deferred); Core 1
// runs a self-driving interaction simulator instead (core1/interaction_sim.h) so the full
// USB/multicore/protocol architecture can be exercised and verified end to end before any
// widget code exists.

#include "hardware/sync.h"
#include "pico/multicore.h"
#include "tusb.h"

#include "control_link.h"
#include "core1/interaction_sim.h"
#include "ipc/rings.h"
#include "pod_state.h"
#include "tunables.h"
#include "watchdog.h"

static pod_state_t g_pod_state;

int main(void)
{
    pod_tunables_init();
    pod_rings_init();
    pod_state_init(&g_pod_state);

    // Core 1 (render/interaction) up first, per the boot order in Pod CLAUDE.md Â§3.4.
    multicore_launch_core1(interaction_sim_core1_entry);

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

    // Genuinely interrupt-driven, not a copy-pasted tud_task()-in-a-tight-loop (Pod CLAUDE.md
    // Â§2.5): sleep until the USB IRQ, the intent ring's doorbell IRQ, or the watchdog nudge
    // alarm wakes this core, then service whatever's actually pending.
    while (true)
    {
        __wfe();
        tud_task();
        control_link_poll(&g_pod_state);
        pod_watchdog_pet_core0();
    }
}

