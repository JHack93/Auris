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

// The Pod going dark for a bus suspend and coming back (docs/pod/02-usb-transport.md §2.10). Off
// stops touch, lets the delivery finish what it holds, and puts the panel into deep standby (~120
// ms); LVGL is simply not ticked meanwhile. On wakes the panel (~440 ms) and touch (~110 ms), restores
// the brightness, and invalidates the whole screen so the next tick redraws it, counting the wake
// as activity so the idle dim starts over. Both beat through their waits.
void lv_port_power_off(void);
void lv_port_power_on(void);

#include <stdbool.h>
#include <stdint.h>

#include "lvgl.h"

// Pushes the input tunables LVGL holds itself (the read period) after a new set was adopted
// (ui/input_tunables.h).
void lv_port_apply_input_tunables(void);

// Drops the press in progress, if any, as though the finger had never been down: its object gets no
// release. For a Bulk transfer taking the screen away mid-gesture (ui/main_screen.c).
void lv_port_cancel_press(void);

// The same, and the finger still down then presses nothing until it is lifted: for a hold that has
// done its job, so the page it opened does not take the same finger as a new press
// (ui/settings_panel.c, the touch lock button).
void lv_port_end_press(void);

// LVGL's clock, ms (lv_conf.h's LV_TICK_CUSTOM_SYS_TIME_EXPR): the SDK's, except during a render
// benchmark run (lv_port_bench_begin below).
uint32_t lv_port_tick_ms(void);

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
//   total_us  the whole frame, until its last band is handed to the delivery — as in normal use,
//             the tail goes out while whatever comes next runs, and only a next frame that finds
//             it still going waits for it
//   bus_us    this core's wait for the panel delivery (display/panel_delivery.h): a buffer not
//             yet handed back — time the rasterizer was NOT hidden behind the delivery
//   rotate_us Core 0's time transposing or reversing the frame's bands for a non-zero orientation
//             (docs/pod/04-display-rendering.md §4.12), which runs alongside the rasterizing
//   px        pixels handed to flush_cb, after rounding
//
// Rasterization is what is left: total - bus.
typedef struct
{
    uint32_t total_us;
    uint32_t bus_us;
    uint32_t rotate_us;
    uint32_t px;
} lv_port_frame_cost_t;

// Renders everything currently invalidated, now, and measures it. Returns with the last band still
// going out.
void lv_port_bench_frame(lv_port_frame_cost_t *out);

// The benchmark's hold on LVGL (ui/render_bench.h), from begin to end:
//
//   - LVGL runs on a clock of its own (lv_port_tick_ms), started at the real time and moved only by
//     lv_port_bench_advance, LV_PORT_BENCH_FRAME_MS per step — a frame as a 60 fps refresh would
//     space them. Animations, momentum, page refreshes and gesture speeds are then the same work on
//     every run, whatever each frame cost.
//   - its own refresh is held and its input timer paused: frames are drawn only by lv_port_bench_frame,
//     and input is read once per advance;
//   - the input is the scripted finger set by lv_port_bench_touch, in logical coordinates (no
//     rotation applied). The panel's real samples are taken and dropped.
//
// The caller steps as fast as frames draw, not on real time: pacing put idle time between frames,
// during which the delivery finished unseen and the chip cooled, so frames measured cheaper than
// back to back. The benchmark's clock therefore ends ahead of the real one; lv_port_bench_end moves
// LVGL's clock forward to keep it there, since it must never go back.
#define LV_PORT_BENCH_FRAME_MS 16u

void lv_port_bench_begin(void);
void lv_port_bench_touch(bool pressed, lv_coord_t x, lv_coord_t y);
void lv_port_bench_advance(void);
void lv_port_bench_end(void);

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

// Zeroes both, and the draw profile below: the dev-tools page's Reset.
void lv_port_frame_stats_reset(void);

// Where a refresh's time goes, by kind of drawing, for the dev-tools page (docs/pod/06-execution-budget.md
// §6.6). Dev builds only, counted for the same refreshes as lv_port_frame_stats and split the same
// way by finger, then filed by how long the refresh took, so slow frames are read apart from the
// cheap ones that would otherwise dilute them.
//
// Each of LVGL's draw callbacks is timed from its own entry to its exit; a call made from inside
// another (a rectangle's background image, a layer blended as an image) counts towards the outer
// one. The kinds:
//
//   rect     rectangles with no radius: backgrounds, borders, outlines, shadows, and the screen's own
//            background
//   rounded  rectangles with a radius, a circle included
//   text     glyphs: lookup, decompression and blending
//   label    a label's own work around its glyphs: line breaking, measuring, alignment — repeated
//            for every band the label crosses (lv_draw_label, wrapped at link time, minus every
//            kind drawn inside it)
//   image    decoded images (an image's decode, before LVGL hands it over, is in `other`)
//   shape    arcs, lines and polygons
//   layer    layers: their buffer set-up and the blend back, for objects with opacity or a transform
//   custom   drawing done by our own code straight into the band (lv_port_draw_custom_begin): the
//            settings discs' ring mask
//   layout   LVGL's layout pass at the start of a refresh (lv_obj_update_layout, wrapped): sizes,
//            positions, flex — less the style lookups made inside it, which are `style`
//   style    resolving style properties (lv_obj_get_style_prop, wrapped) outside any timed draw:
//            in layout, in objects' draw events, anywhere in the refresh. Timed with the core's
//            cycle counter, since it runs ~10k times a frame and the µs timer would distort it.
//   wait     waiting for the panel delivery (display/panel_delivery.h) to hand a buffer back
//   other    the rest of the refresh: the object-tree walk, invalidation, the per-band set-up and
//            draw events, and the timing itself
//
// Two counts sit beside the times, to say what `other` is made of: `obj_draws`, how many times an
// object's background was prepared for drawing (once per object, part and band — the tree walk's
// volume), and `style_reads`, how many style properties were resolved (lv_obj_get_style_prop, also
// wrapped). Both cover the whole refresh, layout included.
//
// `core0_us` is Core 0's delivery work — rotating, addressing and sending bands — since the previous
// filed refresh. It runs alongside this core's time rather than inside it, so it is not a kind.
//
// `masked_us` is the share of the drawing kinds that ran with a mask active over the drawn area — a
// parent's rounded clip, a page's ring — and is already counted in its kind; a glyph counts as
// masked when any mask is active, since LVGL gives a glyph no area to test.
//
// Frames are filed by their refresh time: slow under 25 fps (over 40 ms), mid 25-45 fps, fast over
// 45 fps (under 22.2 ms). Times are in µs, from the refresh timer's entry to LVGL's report of it.
enum
{
    LV_PORT_DRAW_RECT = 0,
    LV_PORT_DRAW_ROUNDED,
    LV_PORT_DRAW_TEXT,
    LV_PORT_DRAW_LABEL,
    LV_PORT_DRAW_IMAGE,
    LV_PORT_DRAW_SHAPE,
    LV_PORT_DRAW_LAYER,
    LV_PORT_DRAW_CUSTOM,
    LV_PORT_DRAW_LAYOUT,
    LV_PORT_DRAW_STYLE,
    LV_PORT_DRAW_WAIT,
    LV_PORT_DRAW_OTHER,
    LV_PORT_DRAW_KINDS
};

enum
{
    LV_PORT_RANGE_SLOW = 0,
    LV_PORT_RANGE_MID,
    LV_PORT_RANGE_FAST,
    LV_PORT_RANGES
};

#define LV_PORT_RANGE_SLOW_US 40000u // slower than this is under 25 fps
#define LV_PORT_RANGE_FAST_US 22222u // faster than this is over 45 fps

typedef struct
{
    uint32_t frames;
    uint64_t frame_us;
    uint64_t kind_us[LV_PORT_DRAW_KINDS];
    uint64_t masked_us;
    uint64_t obj_draws;
    uint64_t style_reads;
    uint64_t core0_us;
} lv_port_draw_range_t;

// One frame's breakdown: the slowest one of its class.
typedef struct
{
    uint32_t frame_us; // 0: none yet
    uint32_t kind_us[LV_PORT_DRAW_KINDS];
    uint32_t masked_us;
    uint32_t obj_draws;
    uint32_t style_reads;
    uint32_t core0_us;
} lv_port_draw_frame_t;

typedef struct
{
    lv_port_draw_range_t range[LV_PORT_RANGES];
    lv_port_draw_frame_t worst;
} lv_port_draw_stats_t;

// Indexed by LV_PORT_FRAMES_*. Live: read it on this core, between refreshes.
const lv_port_draw_stats_t *lv_port_draw_stats(void);

// Times drawing our own code does inside a draw event, as LV_PORT_DRAW_CUSTOM: begin returns the
// start, end files it. Nested inside another timed draw, it counts towards that one instead.
uint32_t lv_port_draw_custom_begin(void);
void lv_port_draw_custom_end(uint32_t t0);
#endif
