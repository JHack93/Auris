// FT6146 capacitive touch controller, I2C1 at 0x38 (docs/pod/05-touch-interaction.md §5.1).
//
// Single-touch only — FT6146_LCD_TOUCH_MAX_POINTS is 1 in the vendor BSP even though its touch
// struct has room for five. No pinch or rotate is physically possible on this panel, so every
// gesture in this UI is built from single-touch primitives.
//
// IRQ-gated, not polled: the GPIO 20 falling edge sets a flag and the I2C bus is touched only when
// that flag is set, so an untouched panel costs no bus traffic at all (root CLAUDE.md §4.1).
//
// Core 1 only, like everything else in the UI path (docs/pod/03-multicore.md §3.2).
#pragma once

#include <stdbool.h>
#include <stdint.h>

// Resets the controller and arms its interrupt. Blocks ~110 ms in the reset sequence, so `beat` is
// pulsed through it for docs/pod/03-multicore.md §3.4's reason — the shared watchdog cannot tell a core asleep in a long
// routine from a wedged one. May be NULL.
void ft6146_init(void (*beat)(void));

// The current contact, if any. Returns true while a finger is down, with `x`/`y` clamped to the
// panel. Reads the bus only when the controller has said there is something new (or when a
// contact has gone suspiciously quiet — see the guard in the implementation).
bool ft6146_get_point(uint16_t *x, uint16_t *y);

#ifdef POD_DEV_TOOLS
// Instrumentation for "is a tap ever lost, and where". Dev builds only.
//
// The question this answers cannot be answered by feel: a tap that never reaches LVGL leaves no
// trace anywhere else, and "it seems better now" is exactly the kind of verdict this project has
// already learned to distrust. Read by the dev-tools page. Counted on this core whether or not the
// page is open — a few increments per touch read, nothing while the panel is untouched — because
// touch is Core 1's and nothing else could count it; not counted while the page has recording
// stopped (ipc/diag_mailbox.h, docs/pod/04-display-rendering.md §4.9).
typedef struct
{
    uint32_t irq_count;     // falling edges seen by the ISR — the controller's own view
    uint32_t reads;         // I2C reports actually fetched
    uint32_t empty_reads;   // reports fetched that showed no contact at all
    uint32_t recovered;     // contacts that had already ended by the time we read, rebuilt anyway
    uint32_t max_latency_ms; // longest an interrupt waited to be serviced — Core 1's responsiveness
} ft6146_stats_t;

void ft6146_get_stats(ft6146_stats_t *out);

// Zeroes every counter: the dev-tools page's Reset. Core 1, like the counting.
void ft6146_reset_stats(void);
#endif
