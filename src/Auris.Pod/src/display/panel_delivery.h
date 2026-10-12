// Panel delivery: getting rendered bands from LVGL's buffers onto the panel, on Core 0.
//
// Core 1 is dedicated to rendering (docs/pod/03-multicore.md §3.2); everything after a band is
// drawn — the rotation, the panel's address window, the DMA transfers and the brightness command
// that shares their bus — is I/O, and runs on Core 0 in its idle time. Core 1 hands a band over
// and goes straight on to drawing the next one.
//
// Two sides, one queue between them:
//
//   Core 1 (producer)  panel_delivery_submit_* and the queries below. Never touches the bus.
//   Core 0 (consumer)  panel_delivery_service, from its sleep loop, woken by an event: Core 1's
//                      submit and the DMA's completion both raise one (__sev / the DMA interrupt),
//                      so no wake is lost to the gap between a check and the sleep.
//
// A band's buffer belongs to Core 0 until it is released (panel_delivery_band_released): at 0° and
// 180° when its transfer has left the pins, at 90° and 270° as soon as it has been transposed into
// the rotation buffers — the bus then goes on sending from those while LVGL reuses its own.
//
// Before the hand-over (panel bring-up in lv_port_init) the bus is Core 1's and is driven directly
// through display/co5300.h; after the first submit it is Core 0's alone, except while the Pod goes
// dark for a bus suspend and comes back: with the delivery idle, Core 1 drives the panel's power-off
// and power-on sequences directly (docs/pod/02-usb-transport.md §2.10).
#pragma once

#include <stdbool.h>
#include <stdint.h>

#include "display/co5300.h"

// Lines per rotation buffer: half of lv_port.c's 44-line band, so a rotated band goes out in two
// transfers, the second transposed while the first is on the bus — all on Core 0, while Core 1
// draws the next band. Half the RAM of band-sized buffers. Even, for the panel's 2-pixel
// addressing (docs/pod/04-display-rendering.md §4.3).
#define PANEL_ROT_LINES 22

// --- Core 1 ---

// Queues a band for the panel. `area` is in LVGL's logical frame and already snapped to the panel's
// 2-pixel grid; `quarter_turns` (0..3, clockwise) is how it is turned on the way out. `pixels` stays
// Core 0's until panel_delivery_band_released() says otherwise. At most one band is outstanding
// at a time — LVGL waits for the release before handing over the next one.
void panel_delivery_submit_band(const co5300_area_t *area, uint16_t *pixels, uint8_t quarter_turns);

// Queues a brightness change, sent after every band queued before it.
void panel_delivery_submit_brightness(uint8_t level);

// True once the last band submitted no longer needs its buffer.
bool panel_delivery_band_released(void);

// True when everything submitted is on the panel and the bus is idle.
bool panel_delivery_idle(void);

// --- Core 0 ---

// Does whatever delivery work is ready: finishes a transfer, starts the next, transposes the next
// rotated chunk. Bounded — at most one chunk's transpose — and never waits on the bus.
void panel_delivery_service(void);

#ifdef POD_DEV_TOOLS
// Core 0's running totals since boot, in µs: all delivery work, and the transposing within it. Read
// on Core 1 as differences (the draw profile, the render benchmark).
uint32_t panel_delivery_work_us(void);
uint32_t panel_delivery_rotate_us(void);
#endif
