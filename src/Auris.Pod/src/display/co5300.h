// CO5300 round AMOLED panel, 466x466, RGB565 (docs/pod/04-display-rendering.md §4.1).
//
// Register numbers, the init sequence, the 6-pixel column offset and the pin map are all panel
// and board facts taken from the vendor BSP — the one category root CLAUDE.md's reference-material
// rule exists for. The structure around them is ours: a synchronous command path, an asynchronous
// pixel path with an explicit wait, and a source-free black fill.
//
// Core 1 only, like the transport beneath it (display/qspi_pio.h).
#pragma once

#include <stdint.h>

#define CO5300_WIDTH 466
#define CO5300_HEIGHT 466

// A write window. The panel addresses columns and rows in 2-pixel units, so x1/y1 must be EVEN
// and x2/y2 ODD — a real CO5300 addressing requirement, not LVGL boilerplate (docs/pod/04-display-rendering.md §4.3). Every
// caller here goes through co5300_area_is_aligned first.
typedef struct
{
    uint16_t x1;
    uint16_t y1;
    uint16_t x2; // inclusive
    uint16_t y2; // inclusive
} co5300_area_t;

static inline uint32_t co5300_area_pixels(const co5300_area_t *a)
{
    return (uint32_t)(a->x2 - a->x1 + 1) * (uint32_t)(a->y2 - a->y1 + 1);
}

static inline int co5300_area_is_aligned(const co5300_area_t *a)
{
    return ((a->x1 & 1u) == 0u) && ((a->y1 & 1u) == 0u) && ((a->x2 & 1u) == 1u) && ((a->y2 & 1u) == 1u);
}

// Powers, resets and initialises the panel. `beat` is pulsed during the sequence's blocking
// delays (~440 ms of resets and sleep-out in total) and may be NULL.
//
// It is a parameter rather than an internal call because of docs/pod/03-multicore.md §3.4: the shared watchdog only pets
// when BOTH cores have advanced, and it cannot tell a core asleep in a long synchronous routine
// from a wedged one — a 4.9 s drag built from plain sleeps rebooted the Pod on hardware. Any long
// blocking routine has to beat while it runs, so this one takes the means to do it rather than
// leaving the rule as a comment somebody has to remember.
void co5300_init(void (*beat)(void));

// The bus suspend's pair (docs/pod/02-usb-transport.md §2.10): off puts the panel into deep standby
// (~120 ms, beaten through), on runs the reset and init sequence of co5300_init again (~440 ms),
// leaving GRAM undefined and the brightness at its init value. Both drive the bus directly, so
// they run only while the panel delivery is idle and nothing else is submitted.
void co5300_power_off(void (*beat)(void));
void co5300_power_on(void (*beat)(void));

// The panel's own brightness register, 0..255, unmapped. What range of it the Pod actually uses is
// decided above this layer (ui/lv_port.c) — this is only the hardware. Synchronous — the vendor
// defers this behind a flag because it calls it during a flush; nothing here does, so there is no
// flag to get out of step.
void co5300_set_brightness_raw(uint8_t level);

// Starts a pixel write into `area` and returns immediately. `pixels` must stay valid until
// co5300_wait() returns, and holds one RGB565 value per pixel, row-major.
//
// Byte order: the pixel bytes go to the panel exactly as they sit in memory, and the panel reads
// RGB565 MSB-first — so a little-endian uint16_t must be stored ALREADY SWAPPED. Confirmed on
// hardware 2026-09-19 (docs/pod/04-display-rendering.md §4.1). LVGL stores them swapped
// (LV_COLOR_16_SWAP in lv_conf.h); nothing here reorders anything.
void co5300_flush_begin(const co5300_area_t *area, const uint16_t *pixels);

// Starts a black fill of `area` and returns immediately. Needs no buffer at all (see
// auris_qspi_zero_begin) — and on AMOLED, black is the sub-pixels switched off, so it is also
// the cheapest thing the panel can show (docs/pod/04-display-rendering.md §4.5).
void co5300_clear_begin(const co5300_area_t *area);

// Waits for the transfer started above to finish and releases the panel's chip select. Must be
// called before the next co5300_* call; calling it when nothing is in flight is harmless.
void co5300_wait(void);
