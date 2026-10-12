// FT6146 capacitive touch controller, I2C1 at 0x38 (docs/pod/05-touch-interaction.md §5.1).
//
// Single-touch only — FT6146_LCD_TOUCH_MAX_POINTS is 1 in the vendor BSP even though its touch
// struct has room for five. No pinch or rotate is physically possible on this panel, so every
// gesture in this UI is built from single-touch primitives.
//
// Interrupt-driven and asynchronous: the GPIO 20 falling edge starts a report read that the I2C
// controller runs on its own, and its completion interrupt turns the report into a timestamped
// sample in a queue. No core waits on the bus, and every report the controller raises is read when
// it is raised, whatever the renderer is doing. An untouched panel costs no bus traffic at all
// (root CLAUDE.md §4.1).
//
// Core 1 only, like everything else in the UI path (docs/pod/03-multicore.md §3.2): both interrupts
// are registered on Core 1 by ft6146_init, so the queue's producer and consumer share a core and
// nothing about touch crosses the cores. The driver owns I2C1 outright — no other code may use the
// bus, since a transfer may be in flight at any moment.
#pragma once

#include <stdbool.h>
#include <stdint.h>

// One reading, in panel coordinates (clamped to the panel), with the time the controller raised it
// (ms since boot — LVGL's tick, lv_conf.h's LV_TICK_CUSTOM).
typedef struct
{
    uint16_t x;
    uint16_t y;
    bool pressed;
    uint32_t t_ms;
} ft6146_sample_t;

// Resets the controller and arms its interrupts. Blocks ~110 ms in the reset sequence, so `beat` is
// pulsed through it for docs/pod/03-multicore.md §3.4's reason — the shared watchdog cannot tell a
// core asleep in a long routine from a wedged one. May be NULL. Must run on Core 1.
void ft6146_init(void (*beat)(void));

// The bus suspend's pair (docs/pod/02-usb-transport.md §2.10). Off stops reading, queues a release
// if a finger was down, and puts the controller into hibernate; on resets it out of hibernate
// (~110 ms, `beat` pulsed through it) and re-arms the interrupts. Core 1.
void ft6146_power_off(void);
void ft6146_power_on(void (*beat)(void));

// The next reading. Returns true with the oldest queued sample, and `more` says whether others
// follow; returns false when nothing is queued, with the current state stamped now.
//
// Also runs the driver's two guards, which is why it must be called regularly (LVGL's input read
// does): a contact gone quiet for contact_confirm_ms is asked about directly, and a transfer stuck on
// the bus is aborted. Both run only while something is already in progress, so an idle panel still
// costs nothing.
bool ft6146_take(ft6146_sample_t *out, bool *more);

#ifdef POD_DEV_TOOLS
// Instrumentation for "is a tap ever lost, and where", and for what touch costs. Dev builds only.
//
// The question this answers cannot be answered by feel: a tap that never reaches LVGL leaves no
// trace anywhere else, and "it seems better now" is exactly the kind of verdict this project has
// already learned to distrust. Read by the dev-tools page. Counted on this core whether or not the
// page is open — a few increments per touch read, nothing while the panel is untouched — because
// touch is Core 1's and nothing else could count it; not counted while the page has recording
// stopped (ipc/diag_mailbox.h, docs/pod/04-display-rendering.md §4.9).
typedef struct
{
    uint32_t irq_count;      // falling edges seen by the ISR — the controller's own view
    uint32_t reads;          // I2C reports actually fetched
    uint32_t empty_reads;    // reports fetched that showed no contact at all
    uint32_t recovered;      // contacts that had already ended by the time we read, rebuilt anyway
    uint32_t max_latency_ms; // longest from the controller's interrupt to LVGL taking the sample
    uint32_t failed_reads;   // transfers the bus refused (NACK, abort) or that were aborted as stuck
    uint32_t read_us_total;  // bus time of every transfer, µs — divided by reads + failed_reads for the average
    uint32_t read_us_max;    // the longest single transfer on the bus, µs
    uint32_t cpu_us_total;   // CPU time in the touch interrupts, µs — what touch actually costs Core 1
} ft6146_stats_t;

void ft6146_get_stats(ft6146_stats_t *out);

// Zeroes every counter: the dev-tools page's Reset. Core 1, like the counting.
void ft6146_reset_stats(void);

// Whether any pressed sample was produced since the last call; clears it. For the frame statistics'
// finger-down split (ui/lv_port.h).
bool ft6146_take_pressed_seen(void);
#endif
