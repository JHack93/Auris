// Auris Pod firmware entry point — Core 0 = I/O (USB, protocol, panel delivery), Core 1 = rendering
// and interaction (docs/pod/03-multicore.md §3.2). Core 1 runs LVGL, touch, the main screen and the
// settings panel, and replays host injections (core1/core1_main.h).

#include "hardware/sync.h"
#include "pico/multicore.h"
#include "tusb.h"

#include "chip_info.h"
#include "control_link.h"
#include "core1/core1_main.h"
#include "display/panel_delivery.h"
#include "ipc/rings.h"
#include "pod_power.h"
#include "pod_settings.h"
#include "pod_state.h"
#include "storage/xip_map.h"
#include "temp_monitor.h"
#include "watchdog.h"

static pod_state_t g_pod_state;

int main(void)
{
#ifdef POD_DEV_TOOLS
    // First: the reset flags read differently once our own watchdog is running (chip_info.h).
    chip_info_capture_reset();
#endif
    // Before anything reads the settings region through XIP: from an A/B slot it is unmapped
    // until this runs (storage/xip_map.h).
    pod_xip_map_init();

    // Before Core 1 launches, because the display is Core 1's and brightness is decided here.
    // Loading is a plain XIP read with none of a write's hazards (storage/settings_store.c), so
    // being this early costs nothing and asks nothing of the other core.
    pod_settings_init();

    pod_rings_init();
    pod_state_init(&g_pod_state);

#ifdef POD_DEV_TOOLS
    // While nothing runs on that stack yet: the Info page reads Core 1's peak from it (chip_info.h).
    chip_info_paint_core1_stack();
#endif

    // Core 1 (render/interaction) up first, per the boot order in docs/pod/03-multicore.md §3.4.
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

#ifdef POD_DEV_TOOLS
    // From boot, so the boot peak and the 5-minute window cover the whole uptime.
    temp_monitor_init();
#endif

    // Genuinely interrupt-driven, not a copy-pasted tud_task()-in-a-tight-loop (Pod CLAUDE.md
    // §2.5): sleep until the USB IRQ, the intent ring's doorbell IRQ, the watchdog nudge alarm, or
    // the panel delivery's events (Core 1 handing over a band, a transfer completing) wake this
    // core, then service whatever's actually pending.
    while (true)
    {
        __wfe();
        // The pod_watchdog_stage calls are a dev-build breadcrumb for a watchdog post-mortem (watchdog.h).
        pod_watchdog_stage(POD_WD_STAGE_USB);
        tud_task();
        pod_watchdog_stage(POD_WD_STAGE_PANEL);
        // Bounded — one chunk's transpose at most — and never waits on the bus, so USB keeps its
        // latency (display/panel_delivery.h, docs/pod/03-multicore.md §3.2).
        panel_delivery_service();
        pod_watchdog_stage(POD_WD_STAGE_LINK);
        control_link_poll(&g_pod_state);
        // Once Core 1 reports the Pod dark during a bus suspend: the clock and voltage come down
        // (pod_power.h). Core 1's report wakes this loop.
        pod_watchdog_stage(POD_WD_STAGE_POWER);
        pod_power_service(&g_pod_state);
        // Here rather than on Core 1 because a commit parks Core 1, and a core cannot park itself
        // (pod_settings.h). Requested only when the settings panel closes.
        pod_watchdog_stage(POD_WD_STAGE_SETTINGS);
        pod_settings_service_commit_request();
#ifdef POD_DEV_TOOLS
        pod_watchdog_stage(POD_WD_STAGE_TEMP);
        temp_monitor_service();
#endif
        pod_watchdog_pet_core0();
    }
}

