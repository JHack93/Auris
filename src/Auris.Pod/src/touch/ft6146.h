// FT6146 capacitive touch controller, I2C1 at 0x38 (CLAUDE.md §5.1).
//
// Single-touch only — FT6146_LCD_TOUCH_MAX_POINTS is 1 in the vendor BSP even though its touch
// struct has room for five. No pinch or rotate is physically possible on this panel, so every
// gesture in this UI is built from single-touch primitives.
//
// IRQ-gated, not polled: the GPIO 20 falling edge sets a flag and the I2C bus is touched only when
// that flag is set, so an untouched panel costs no bus traffic at all (root CLAUDE.md §4.1).
//
// Core 1 only, like everything else in the UI path (§3.2).
#pragma once

#include <stdbool.h>
#include <stdint.h>

// Resets the controller and arms its interrupt. Blocks ~110 ms in the reset sequence, so `beat` is
// pulsed through it for §3.4's reason — the shared watchdog cannot tell a core asleep in a long
// routine from a wedged one. May be NULL.
void ft6146_init(void (*beat)(void));

// The current contact, if any. Returns true while a finger is down, with `x`/`y` clamped to the
// panel. Reads the bus only when the controller has said there is something new (or when a
// contact has gone suspiciously quiet — see the guard in the implementation).
bool ft6146_get_point(uint16_t *x, uint16_t *y);

// Instrumentation for "is a tap ever lost, and where".
//
// The question this answers cannot be answered by feel: a tap that never reaches LVGL leaves no
// trace anywhere else, and "it seems better now" is exactly the kind of verdict this project has
// already learned to distrust. Read by the dev-tools panel; free when nobody looks.
typedef struct
{
    uint32_t irq_count;     // falling edges seen by the ISR — the controller's own view
    uint32_t reads;         // I2C reports actually fetched
    uint32_t empty_reads;   // reports fetched that showed no contact at all
    uint32_t recovered;     // contacts that had already ended by the time we read, rebuilt anyway
    uint32_t max_latency_ms; // longest an interrupt waited to be serviced — Core 1's responsiveness
} ft6146_stats_t;

void ft6146_get_stats(ft6146_stats_t *out);

#ifdef POD_DEV_TOOLS
// --- First-tap-lost investigation (docs/clipboard/pod-first-tap-lost.md) --------------------------
//
// TEMPORARY: lives on the debug/pod-first-tap-lost branch and goes once the bug is understood.
// Everything here is read or triggered from the Touch page and costs nothing otherwise, except the
// wake record, whose bookkeeping is a comparison per serviced interrupt plus one burst of register
// reads after each long silence.

// Registers read back, in this order: G_CTRL, time-to-monitor, active and monitor scan periods
// (FT6x36 names, unverified for this part), interrupt mode, power mode, chip ID (a sanity check that
// the read itself works).
#define FT6146_DIAG_REG_COUNT 7
extern const uint8_t ft6146_diag_regs[FT6146_DIAG_REG_COUNT];

// Silence after which the next interrupt starts a new wake record.
#define FT6146_WAKE_IDLE_MS 30000u
#define FT6146_WAKE_EVENTS 6

typedef struct
{
    uint32_t at_ms;   // since the record's first interrupt
    uint8_t td;       // TD_STATUS: the number of contacts the report showed
    uint8_t event;    // the event flag: 0 press, 1 lift, 2 contact, 3 none
    uint8_t edges;    // interrupt edges coalesced into this read
    uint16_t x;       // raw, as the report gave them — before clamping, so garbage stays visible
    uint16_t y;
} ft6146_wake_event_t;

// What the first interrupts after a long silence looked like, kept until the next long silence so
// the swallowed tap survives the touches it takes to reach the page. If the first tap raised no
// interrupt at all, the record starts at the second.
typedef struct
{
    bool valid;
    uint32_t idle_ms;                      // the silence that preceded it
    uint32_t age_ms;                       // how long ago it began (filled in by ft6146_get_wake)
    bool regs_ok;
    uint8_t regs[FT6146_DIAG_REG_COUNT];   // read right after the first report
    uint8_t count;
    ft6146_wake_event_t events[FT6146_WAKE_EVENTS];
} ft6146_wake_t;

void ft6146_get_wake(ft6146_wake_t *out);

// Seen by the ISR itself, independent of whether anything serviced the edge: the first falling edge
// after FT6146_WAKE_IDLE_MS of silence. Compared with the wake record, it says whether a lost tap
// signalled at all.
typedef struct
{
    bool valid;
    uint32_t idle_ms;   // silence before the edge
    uint32_t age_ms;    // how long ago the edge was
    uint32_t edges;     // edges in the first 2 s after it
} ft6146_isr_wake_t;

void ft6146_get_isr_wake(ft6146_isr_wake_t *out);

// Candidate fix: monitor mode scanning as fast as active (0x89 = 0x08) and entered as late as the
// register allows (0x87 = 0xFF). Written once; lost on a controller reset.
bool ft6146_diag_fast_monitor(void);

// Live register read-back. False on a NACK.
bool ft6146_read_regs(uint8_t out[FT6146_DIAG_REG_COUNT]);

// Controls. Clear zeroes the counters and the wake record. Pulse-reset puts the controller back on
// its own defaults WITHOUT writing G_CTRL — what hypothesis 1 says happens on its own — and blocks
// ~110 ms, well inside the watchdog window. Keep-active writes G_CTRL = 0, as boot does.
// Touch reads that got a NACK: each one dropped whatever the interrupt was reporting.
uint32_t ft6146_diag_nack_reads(void);

// NACK probe: DELIBERATE polling, run only from the Touch page while its toggle is on. Each tick
// reads one register (chip ID) and times the episodes in which the controller does not answer.
typedef struct
{
    uint32_t ticks;
    uint32_t nack_ticks;
    uint32_t episodes;
    uint32_t last_ms;       // duration of the last finished episode
    uint32_t min_ms;
    uint32_t max_ms;
    uint32_t last_gap_ms;   // start-to-start between the last two episodes
    uint32_t min_gap_ms;
    uint32_t max_gap_ms;
} ft6146_probe_t;

void ft6146_probe_tick(void);
void ft6146_probe_reset(void);
void ft6146_get_probe(ft6146_probe_t *out);

void ft6146_diag_clear(void);
void ft6146_diag_reset_controller(void);
bool ft6146_diag_keep_active(void);
#endif
