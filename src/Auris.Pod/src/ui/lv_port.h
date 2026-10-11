// LVGL's binding to this board: display driver, draw buffers, tick source.
//
// Every lv_* call that is about the DISPLAY rather than about a widget lives in lv_port.c and
// nowhere else. That is deliberate: docs/pod/04-display-rendering.md §4.4 picks v8 for v1 while acknowledging v8 is
// end-of-life upstream, so a v9 port is deferred cost rather than avoided cost. Keeping the
// driver-facing surface in one file means that port touches this file and the widgets, never
// display/co5300.* or display/qspi_pio.* beneath it.
//
// Core 1 only. LVGL is not thread-safe and every lv_* call must happen on the core that owns it
// (docs/pod/03-multicore.md §3.2) — including the ones in here.
#pragma once

// Brings the panel up and registers it with LVGL. `beat` is pulsed through the ~440 ms of panel
// reset and sleep-out, for docs/pod/03-multicore.md §3.4's reason: the shared watchdog cannot tell a core asleep in a long
// routine from a wedged one. May be NULL.
//
// Reads the persisted brightness (pod_settings.h), which is why pod_settings_init() must have run
// first — that header already states brightness has to be known before the display comes up.
void lv_port_init(void (*beat)(void));

// One LVGL service pass. Rasterizes and flushes only if something was invalidated (docs/pod/04-display-rendering.md §4.2), so a
// steady screen costs a walk of an empty list. Returns once the panel bus is idle again — which is
// also where a brightness change is written to the panel, since the command shares the bus the
// pixels use and must never be sent while a band is in flight.
void lv_port_tick(void);

// Renders everything currently invalidated, now rather than on LVGL's refresh period, and returns
// with the frame completely on the panel: the last band's transfer finished, the bus idle. For a
// frame something else waits on — the updating screen (ui/updating_screen.h).
void lv_port_render_now(void);

#include <stdint.h>

// Quarter turns clockwise, 0..3 (pod_settings.h's orientation). Rotation is done in software, in
// flush_cb: the panel has no usable hardware rotation (the vendor BSP says so outright, and its
// MADCTL write is 0x00 for that reason). Takes effect on the next frame, which it forces to be a
// full repaint. Touch is rotated to match.
void lv_port_set_orientation(uint8_t quarter_turns);

// The backlight has three sources, highest priority first:
//
//   preview  a settings slider being dragged shows the level it is choosing (-1: none)
//   idle     after pod_settings' idle timeout, brightness x dim percentage
//   normal   pod_settings' brightness
//
// Levels are on the USER scale in basis points (0..10000, so 70% x 50% = 3500 keeps its precision),
// and are mapped linearly onto the accepted panel range in lv_port.c only at the last step.
//
// Evaluated on every tick against LVGL's own inactivity clock, which any touch resets — so a touch
// on a dimmed Pod both wakes it and does what it would have done anyway.
void lv_port_backlight_preview(int32_t user_bp);

// When the touch sample LVGL is processing right now was actually taken (lv_tick ms). Samples are
// read by the touch interrupts while frames render and handed over later in a burst, so a gesture
// computing a speed must use this rather than lv_tick_get() — see touch_read_cb in lv_port.c.
uint32_t lv_port_input_time(void);

// The idle level for a brightness and an idle percentage, both 0..100 — shared so the settings
// page's preview shows exactly what idling will.
static inline int32_t lv_port_idle_level_bp(uint8_t brightness, uint8_t dim_percent)
{
    return (int32_t)brightness * dim_percent;
}

#ifdef POD_DEV_TOOLS
// What one frame cost, for the render benchmark (ui/render_bench.h). Dev builds only.
//
//   total_us  the whole frame: rasterization, every band's flush, and the wait for the last one
//   bus_us    time spent waiting for the panel bus to finish the previous transfer — time the
//             rasterizer was NOT hidden behind the DMA
//   rotate_us time spent transposing or reversing bands for a non-zero orientation (docs/pod/04-display-rendering.md §4.12)
//   px        pixels handed to flush_cb, after rounding
//
// Rasterization is what is left: total - bus - rotate.
typedef struct
{
    uint32_t total_us;
    uint32_t bus_us;
    uint32_t rotate_us;
    uint32_t px;
} lv_port_frame_cost_t;

// Renders everything currently invalidated, now, and measures it. Returns with the bus idle.
void lv_port_bench_frame(lv_port_frame_cost_t *out);

// Every refresh LVGL completes in normal use, for the dev-tools page (docs/pod/04-display-rendering.md
// §4.9). Dev builds only; not counted while recording is stopped, nor for the benchmark's frames,
// which it measures itself.
//
// Split by whether a finger was down — in any touch sample since the previous refresh, or in the
// newest one — because touch is what a frame with a finger down pays for and one without does not.
// The refresh a release causes still counts as touched, which is the right side for it: the
// release's own read was paid for there. Times are LVGL's own refresh time (layout, drawing, flushing), in its 1 ms ticks; the
// percentiles come from a 1 ms histogram whose last bin collects everything slower.
//
//   touch_us  CPU time in the touch interrupts since the previous refresh, in µs, filed with this
//             one — touch's cost to the frames. Interrupts between refreshes land here too, so it
//             can only overstate what the frames themselves paid. Before the asynchronous driver
//             (2026-10-11) this was the blocking reads flush_cb made.
typedef struct
{
    uint32_t frames;
    uint32_t avg_ms_x10; // the average, in tenths of a ms
    uint32_t p95_ms;
    uint32_t p99_ms;
    uint32_t max_ms;
    uint32_t touch_us;
    uint32_t total_ms; // the summed refresh time, for touch's share of it
} lv_port_frame_stats_t;

enum
{
    LV_PORT_FRAMES_UNTOUCHED = 0,
    LV_PORT_FRAMES_TOUCHED = 1,
};

// `out` is indexed by the enum above.
void lv_port_frame_stats(lv_port_frame_stats_t out[2]);

// Zeroes both: the dev-tools page's Reset.
void lv_port_frame_stats_reset(void);
#endif
