// Dual-liveness watchdog pet (docs/pod/03-multicore.md §3.4): RP2350 has one shared hardware watchdog,
// not one per core, so a naive pet from Core 0 alone would mask a Core 1 hang. Each core ticks
// its own liveness counter; the real hardware watchdog is only petted when both have advanced
// since the last check.
#pragma once

#include <stdbool.h>

// Core 0 only, once at boot (after multicore_launch_core1): arms the shared HW watchdog and a
// small periodic alarm that exists purely to guarantee Core 0 wakes often enough to check in,
// even when idle (no USB/doorbell traffic) — the same class of deliberate exception to "no
// periodic anything" as LVGL's render tick (docs/pod/02-usb-transport.md §2.5, docs/pod/04-display-rendering.md §4.3: a heartbeat clock, not a
// re-query of external state).
void pod_watchdog_start(void);

// Call once per Core 0 loop wake. Internally pets the real hardware watchdog only if Core 1's
// counter has also advanced since the last successful pet.
void pod_watchdog_pet_core0(void);

// Call once per Core 1 loop iteration.
void pod_watchdog_pet_core1(void);

// Core 1, around the dark state of a bus suspend (docs/pod/02-usb-transport.md §2.10): while parked,
// Core 1 sleeps until an event and owes no beats, and the pet asks only Core 0 for its own. Leaving
// counts as a beat, so the next check after the wake does not find Core 1 behind.
void pod_watchdog_core1_parked(bool parked);
