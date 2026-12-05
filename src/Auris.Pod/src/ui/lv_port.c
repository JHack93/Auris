#include "ui/lv_port.h"

#include <string.h>

#include "lvgl.h"
#include "pico/time.h"

#include "hardware/sync.h" // __wfe while waiting on the delivery

#include "display/co5300.h"
#include "display/panel_delivery.h"
#include "pod_settings.h"
#include "touch/ft6146.h"
#include "ui/input_tunables.h"
#ifdef POD_DEV_TOOLS
#include "hardware/clocks.h"      // the draw profile's cycles-to-µs
#include "hardware/structs/m33.h" // and its cycle counter
#endif

// LVGL's clock (lv_conf.h's LV_TICK_CUSTOM_SYS_TIME_EXPR). During a render benchmark run it is the
// benchmark's own (lv_port_bench_begin): it moves only when a scripted frame advances it, by the
// same step every frame, so animations, momentum and page timers do the same work on every run
// whatever each frame cost. A run ends with its clock ahead of the real one (lv_port.h), so from
// then on LVGL's clock is the real one plus that lead: it never goes back.
#ifdef POD_DEV_TOOLS
static bool s_bench_clock;
static uint32_t s_bench_now_ms;
static uint32_t s_tick_lead_ms;
#endif

uint32_t lv_port_tick_ms(void)
{
#ifdef POD_DEV_TOOLS
    if (s_bench_clock)
    {
        return s_bench_now_ms;
    }
    return to_ms_since_boot(get_absolute_time()) + s_tick_lead_ms;
#else
    return to_ms_since_boot(get_absolute_time());
#endif
}

// Band height, in lines. LVGL walks the object tree and sends every object's draw events once per
// band an object crosses, and on a scrolling page that per-band work — style lookups and the walk —
// was ~60% of a frame (draw profile, 2026-10-11: docs/pod/06-execution-budget.md §6.6). Taller
// bands mean fewer crossings.
//
// 44 rather than another even height: a full screen is 466 / 44 = 10.6 bands, so 11 with the last
// 59% used, where 42 would need a 12th band for 9% of one. 233 is prime, so no even height divides
// 466. Two buffers of 44 lines cost 80 KB; the delivery's rotation buffers are half a band each
// (display/panel_delivery.h), which is what keeps the pair's net cost to +18 KB over 28 lines.
//
// Even on purpose. The panel addresses in 2-pixel units, so round_cb below snaps every area
// outward to even/odd; an odd band height would make LVGL shrink its own chunking to compensate
// (get_max_row in lv_refr.c does handle it, correctly, but there is no reason to make it work).
#define BAND_LINES 44

#define BAND_PIXELS ((uint32_t)CO5300_WIDTH * BAND_LINES)

// Two buffers so a band rasterizes while the previous one is being delivered (docs/pod/04-display-rendering.md
// §4.2): flush_cb hands a band to Core 0's panel delivery (display/panel_delivery.h) and returns,
// and LVGL draws the next one into the other buffer meanwhile. With one buffer both would
// serialize. Word-aligned: the delivery's transpose reads them 32 bits at a time.
static lv_color_t s_buf_a[BAND_PIXELS] __attribute__((aligned(4)));
static lv_color_t s_buf_b[BAND_PIXELS] __attribute__((aligned(4)));

static lv_disp_draw_buf_t s_draw_buf;
static lv_disp_drv_t s_disp_drv;
static lv_indev_drv_t s_indev_drv;
static lv_indev_t *s_indev;

// Software rotation (lv_port_set_orientation). LVGL v8's own sw_rotate is not usable here, for two
// reasons read from lv_refr.c rather than assumed:
//
//   - its 90/270 path flushes out of one temporary buffer chunk after chunk, waiting for each
//     flush in turn — rendering and delivery fully serialized ("legacy behavior", its own FIXME);
//   - its chunk heights come from LV_DISP_ROT_MAX_BUF / width, which is odd for most widths and so
//     breaks the panel's 2-pixel addressing (docs/pod/04-display-rendering.md §4.3) on every chunk after the first.
//
// So LVGL renders the logical, unrotated frame, and the panel delivery turns each band on Core 0
// while Core 1 renders the next.
static uint8_t s_orientation;

// The accepted panel range, in percent of the panel's register (0..255): what 0% and 100% on the
// user scale actually mean (pod_settings.h). The one place this is decided.
//
//   floor   15%  - the lowest a setting can take the panel, still visibly lit, so no choice can
//                  leave a black Pod whose settings control is invisible. ~0x26, where the vendor's
//                  own mapping put its floor (0x25).
//   ceiling 90%  - kept below the panel's peak to spare the OLED.
//
// Hardware calibration, like input_tunables.h — starting values, to be judged on the panel. The
// user scale maps linearly onto this range: brightness 70%, idle 50% gives 67.5% and 41.25% of the
// panel.
#define PANEL_BRIGHTNESS_FLOOR_PCT 15
#define PANEL_BRIGHTNESS_CEILING_PCT 90

// Register value actually on the panel, so a tick that computes the same value writes nothing.
static int16_t s_applied_level = -1;
static int32_t s_preview_bp = -1;

// User-scale basis points (0..10000) -> panel register (0..255), through the accepted range.
static uint8_t panel_level(int32_t user_bp)
{
    if (user_bp < 0)
    {
        user_bp = 0;
    }
    if (user_bp > 10000)
    {
        user_bp = 10000;
    }
    // Panel basis points: floor + user share of the span. 7000 -> 1500 + 7000 * 75 / 100 = 6750.
    const int32_t span = PANEL_BRIGHTNESS_CEILING_PCT - PANEL_BRIGHTNESS_FLOOR_PCT;
    const int32_t panel_bp = PANEL_BRIGHTNESS_FLOOR_PCT * 100 + user_bp * span / 100;
    return (uint8_t)((panel_bp * 255 + 5000) / 10000);
}

// Kept past init for docs/pod/03-multicore.md §3.4's rule rather than for panel bring-up alone: the shared watchdog pets
// only when BOTH cores have advanced, and it cannot tell a core asleep inside a long routine from
// a wedged one. lv_timer_handler() is exactly such a routine — one call rasterizes and flushes
// every invalidated band, and a full-screen repaint is 17 of them — so this core can be inside it
// for far longer than one loop iteration. Beating per band bounds that by a band, not by a frame.
//
// This is the same lesson the 4.9 s simulated drag taught on hardware, arriving through the UI
// that replaced it.
static void (*s_beat)(void);

// The panel's write window is addressed in 2-pixel units: x1/y1 even, x2/y2 odd. A real CO5300
// addressing requirement, not LVGL boilerplate (docs/pod/04-display-rendering.md §4.3), and the same rule co5300_area_is_aligned
// asserts one layer down. Snapping outward can only ever repaint pixels that were already correct.
//
// The clamps are not decoration. LVGL asks for areas that already touch the screen edge, and 465
// is odd so the bottom-right corner needs no growth — but rounding x1/y1 down at 0 must not go
// negative, and nothing here may hand the panel a window past its last row.
static void round_cb(lv_disp_drv_t *drv, lv_area_t *area)
{
    (void)drv;

    area->x1 &= ~1;
    area->y1 &= ~1;
    area->x2 |= 1;
    area->y2 |= 1;

    if (area->x1 < 0)
    {
        area->x1 = 0;
    }
    if (area->y1 < 0)
    {
        area->y1 = 0;
    }
    if (area->x2 > CO5300_WIDTH - 1)
    {
        area->x2 = CO5300_WIDTH - 1;
    }
    if (area->y2 > CO5300_HEIGHT - 1)
    {
        area->y2 = CO5300_HEIGHT - 1;
    }
}

#define N ((lv_coord_t)CO5300_WIDTH)

// The render benchmark's counters (lv_port_bench_frame) and the draw profile's (lv_port_draw_stats).
// They exist in dev builds only.
#ifdef POD_DEV_TOOLS
static uint32_t s_bench_wait_us;
static uint32_t s_bench_px;

// The draw profile (lv_port_draw_stats): the refresh in progress, filed by frame_monitor.
static uint32_t s_draw_cur[LV_PORT_DRAW_KINDS];
static uint32_t s_draw_cur_masked;
static uint32_t s_draw_refr_t0;
static uint32_t s_draw_core0_mark; // Core 0's delivery total when the previous refresh was filed

// Frame statistics in normal use (lv_port_frame_stats). Filled from monitor_cb, one histogram per
// class: 128 bins of 1 ms, the last one collecting everything slower. 1 KB of RAM, dev builds only.
#include "ipc/diag_mailbox.h"

#define FRAME_HIST_BINS 128u

typedef struct
{
    uint32_t frames;
    uint32_t sum_ms;
    uint32_t max_ms;
    uint32_t touch_us;
    uint32_t hist[FRAME_HIST_BINS];
} frame_class_t;

static frame_class_t s_frame_class[2];
static lv_port_draw_stats_t s_draw_stats[2];
static uint32_t s_frame_touch_cpu_us; // the driver's CPU total at the previous refresh
static bool s_benching;               // the benchmark's frames are its own to measure
#endif

// Hands the band to Core 0's panel delivery and returns at once: LVGL goes on to draw the next band
// into its other buffer while this one is turned, addressed and sent (display/panel_delivery.h).
//
// The buffer is reported ready only when the delivery has released it — at 0° and 180° when its
// transfer has left the pins, at 90° and 270° once it has been transposed. LVGL asks for that
// before it reuses the buffer (wait_cb), so a band that renders faster than the previous one is
// delivered waits there, and never draws over pixels still being read.
//
// Byte order is LVGL's job, not ours: LV_COLOR_16_SWAP=1 in lv_conf.h means lv_color_t already
// holds RGB565 with the bytes in the order the panel reads them (docs/pod/04-display-rendering.md
// §4.9). Nothing below reorders them.
static bool s_flush_pending; // a band handed over and not yet reported ready to LVGL

static void flush_cb(lv_disp_drv_t *drv, const lv_area_t *area, lv_color_t *pixels)
{
    (void)drv;
    if (s_beat != NULL)
    {
        s_beat();
    }
#ifdef POD_DEV_TOOLS
    s_bench_px += (uint32_t)lv_area_get_width(area) * (uint32_t)lv_area_get_height(area);
#endif
    const co5300_area_t a = {.x1 = (uint16_t)area->x1, .y1 = (uint16_t)area->y1, .x2 = (uint16_t)area->x2,
                             .y2 = (uint16_t)area->y2};
    s_flush_pending = true;
    panel_delivery_submit_band(&a, (uint16_t *)pixels, s_orientation);
}

// Reports the handed-over band ready once the delivery has released it. Core 1, so lv_* stays here.
static bool flush_poll(void)
{
    if (s_flush_pending && panel_delivery_band_released())
    {
        s_flush_pending = false;
        lv_disp_flush_ready(&s_disp_drv);
    }
    return !s_flush_pending;
}

// LVGL calls this in a loop while it waits for a buffer to come back. Asleep between checks: the
// delivery raises an event as it releases a band, and the touch interrupts wake it too.
static void wait_cb(lv_disp_drv_t *drv)
{
    (void)drv;
#ifdef POD_DEV_TOOLS
    const uint32_t t0 = time_us_32();
#endif
    if (!flush_poll())
    {
        __wfe();
        (void)flush_poll();
    }
#ifdef POD_DEV_TOOLS
    const uint32_t dt = time_us_32() - t0;
    s_bench_wait_us += dt;
    s_draw_cur[LV_PORT_DRAW_WAIT] += dt;
#endif
}

// Until every band handed over is on the panel, beating meanwhile: the delivery can be held up by a
// flash write on Core 0 (docs/pod/03-multicore.md §3.4).
static void delivery_drain(void)
{
    while (!panel_delivery_idle())
    {
        if (s_beat != NULL)
        {
            s_beat();
        }
        __wfe();
    }
    (void)flush_poll();
}

// Touch input.
//
// LVGL reads its input device only between timer runs, and a frame of a full-screen slide can take
// tens of ms — so read only then, a normal-speed swipe would arrive as one or two samples and the
// settings panel could not tell a flick from a finger that had stopped. The driver therefore reads
// every report the controller raises, from its own interrupts, while frames render (touch/ft6146.h),
// and queues each with the time it was raised. touch_read_cb hands LVGL every queued sample in order
// (continue_reading), and lv_port_input_time() tells a gesture when the one being processed was
// taken, which is what its speed has to be computed from.
//
// Until 2026-10-11 flush_cb sampled the controller once per band instead, with a blocking read that
// cost 9.3% of every frame drawn with a finger down (docs/pod/06-execution-budget.md §6.6).
static uint32_t s_input_time;

uint32_t lv_port_input_time(void)
{
    return s_input_time;
}

// LVGL calls this on its own timer (read_period_ms). That is a periodic function CALL, not a
// periodic bus read: it takes what the touch interrupts have already queued, and touches the bus
// only through the driver's guards, which run only while a contact or a transfer is in progress.
// docs/pod/05-touch-interaction.md §5.1 records this as the accepted reading of root CLAUDE.md §4.1.
#ifdef POD_DEV_TOOLS
// The benchmark's finger: while a run holds the input, LVGL reads this instead of the panel, in the
// logical frame (no rotation applied, so a script reads the same at every orientation).
static bool s_bench_input;
static lv_indev_data_t s_bench_sample;
#endif

static void touch_read_cb(lv_indev_drv_t *drv, lv_indev_data_t *data)
{
    (void)drv;

#ifdef POD_DEV_TOOLS
    if (s_bench_input)
    {
        // A real finger changes nothing while a script runs: its samples are taken and dropped, so
        // the driver's queue does not back up and its guards keep running.
        ft6146_sample_t dropped;
        bool more = true;
        while (more && ft6146_take(&dropped, &more))
        {
        }
        s_input_time = s_bench_now_ms;
        data->point = s_bench_sample.point;
        data->state = s_bench_sample.state;
        data->continue_reading = false;
        return;
    }
#endif

    ft6146_sample_t s;
    bool more = false;
    (void)ft6146_take(&s, &more);
    s_input_time = s.t_ms;
    data->continue_reading = more;
    const bool pressed = s.pressed;

    // The inverse of flush_cb's mapping: the controller reports physical coordinates, LVGL works in
    // the logical (rotated) frame.
    const lv_coord_t px = (lv_coord_t)s.x;
    const lv_coord_t py = (lv_coord_t)s.y;
    switch (s_orientation)
    {
    case 1:
        data->point.x = py;
        data->point.y = N - 1 - px;
        break;
    case 2:
        data->point.x = N - 1 - px;
        data->point.y = N - 1 - py;
        break;
    case 3:
        data->point.x = N - 1 - py;
        data->point.y = px;
        break;
    default:
        data->point.x = px;
        data->point.y = py;
        break;
    }
    data->state = pressed ? LV_INDEV_STATE_PRESSED : LV_INDEV_STATE_RELEASED;
}

#ifdef POD_PERF_MONITOR
// Diagnostic readout (CMake POD_PERF_MONITOR), refreshed twice a second:
//   F  refreshes completed in the last period, as a rate
//   R  the slowest single refresh in it, in ms — render plus flush, what a stutter is made of
//   A  the average refresh
//   M  LVGL heap in use, and its fragmentation
// LVGL reports each refresh through monitor_cb, so nothing here is estimated.
#define PERF_PERIOD_MS 500

static lv_obj_t *s_perf_label;
static uint32_t s_perf_frames;
static uint32_t s_perf_max_ms;
static uint32_t s_perf_sum_ms;
static uint32_t s_perf_since;

static void perf_monitor(uint32_t time_ms)
{
    s_perf_frames++;
    s_perf_sum_ms += time_ms;
    if (time_ms > s_perf_max_ms)
    {
        s_perf_max_ms = time_ms;
    }
}

static void perf_tick(void)
{
    if (s_perf_label == NULL)
    {
        // On the system layer, above even the settings panel, and NOT clickable: a touch on it
        // passes straight through, so it never gets in the way of a gesture. Low in the circle,
        // under the mute area, where the chord is still wide enough for the lines.
        s_perf_label = lv_label_create(lv_layer_sys());
        lv_obj_set_style_text_font(s_perf_label, &lv_font_unscii_16, LV_PART_MAIN);
        lv_obj_set_style_text_color(s_perf_label, lv_color_hex(0x30FF60), LV_PART_MAIN);
        lv_obj_set_style_bg_color(s_perf_label, lv_color_black(), LV_PART_MAIN);
        lv_obj_set_style_bg_opa(s_perf_label, LV_OPA_70, LV_PART_MAIN);
        lv_obj_align(s_perf_label, LV_ALIGN_CENTER, 0, 120);
        lv_label_set_text(s_perf_label, "");
        lv_obj_clear_flag(s_perf_label, LV_OBJ_FLAG_CLICKABLE);
        s_perf_since = lv_tick_get();
    }
    const uint32_t elapsed = lv_tick_elaps(s_perf_since);
    if (elapsed < PERF_PERIOD_MS)
    {
        return;
    }
    lv_mem_monitor_t mem;
    lv_mem_monitor(&mem);
    // The label's own redraw counts as a refresh, so an idle screen reads about F2, not F0.
    lv_label_set_text_fmt(s_perf_label, "F%lu R%lu A%lu\nM%u%% frag%u%%",
                          (unsigned long)(s_perf_frames * 1000u / elapsed), (unsigned long)s_perf_max_ms,
                          (unsigned long)(s_perf_frames ? s_perf_sum_ms / s_perf_frames : 0u),
                          (unsigned)mem.used_pct, (unsigned)mem.frag_pct);
    s_perf_frames = 0;
    s_perf_max_ms = 0;
    s_perf_sum_ms = 0;
    s_perf_since = lv_tick_get();
}
#endif

#ifdef POD_DEV_TOOLS
// The draw profile (lv_port_draw_stats). LVGL 8's software renderer reaches every primitive through
// its draw context's callbacks, so each is wrapped once, after registration, with a call-through
// that times it. Only the outermost call is timed: a nested one is already inside its parent's time.
static lv_draw_ctx_t s_draw_orig; // the renderer's own callbacks
static uint8_t s_draw_depth;

typedef struct
{
    uint32_t t0;
    bool outer;
    bool masked;
} draw_span_t;

// The mask test runs before the clock starts, so its cost lands in `other`, not in the kind.
static draw_span_t draw_begin(const lv_area_t *area)
{
    draw_span_t s = {.outer = s_draw_depth++ == 0u};
    if (s.outer)
    {
        s.masked = lv_draw_mask_is_any(area);
        s.t0 = time_us_32();
    }
    return s;
}

static void draw_end(const draw_span_t *s, unsigned kind)
{
    s_draw_depth--;
    if (s->outer)
    {
        const uint32_t dt = time_us_32() - s->t0;
        s_draw_cur[kind] += dt;
        if (s->masked)
        {
            s_draw_cur_masked += dt;
        }
    }
}

static void wrap_draw_rect(lv_draw_ctx_t *ctx, const lv_draw_rect_dsc_t *dsc, const lv_area_t *coords)
{
    const draw_span_t s = draw_begin(coords);
    s_draw_orig.draw_rect(ctx, dsc, coords);
    draw_end(&s, dsc->radius != 0 ? LV_PORT_DRAW_ROUNDED : LV_PORT_DRAW_RECT);
}

static void wrap_draw_bg(lv_draw_ctx_t *ctx, const lv_draw_rect_dsc_t *dsc, const lv_area_t *coords)
{
    const draw_span_t s = draw_begin(coords);
    s_draw_orig.draw_bg(ctx, dsc, coords);
    draw_end(&s, dsc->radius != 0 ? LV_PORT_DRAW_ROUNDED : LV_PORT_DRAW_RECT);
}

static void wrap_draw_letter(lv_draw_ctx_t *ctx, const lv_draw_label_dsc_t *dsc, const lv_point_t *pos,
                             uint32_t letter)
{
    const draw_span_t s = draw_begin(NULL);
    s_draw_orig.draw_letter(ctx, dsc, pos, letter);
    draw_end(&s, LV_PORT_DRAW_TEXT);
}

static void wrap_draw_img_decoded(lv_draw_ctx_t *ctx, const lv_draw_img_dsc_t *dsc, const lv_area_t *coords,
                                  const uint8_t *map, lv_img_cf_t cf)
{
    const draw_span_t s = draw_begin(coords);
    s_draw_orig.draw_img_decoded(ctx, dsc, coords, map, cf);
    draw_end(&s, LV_PORT_DRAW_IMAGE);
}

static void wrap_draw_arc(lv_draw_ctx_t *ctx, const lv_draw_arc_dsc_t *dsc, const lv_point_t *center,
                          uint16_t radius, uint16_t start_angle, uint16_t end_angle)
{
    const draw_span_t s = draw_begin(ctx->clip_area);
    s_draw_orig.draw_arc(ctx, dsc, center, radius, start_angle, end_angle);
    draw_end(&s, LV_PORT_DRAW_SHAPE);
}

static void wrap_draw_line(lv_draw_ctx_t *ctx, const lv_draw_line_dsc_t *dsc, const lv_point_t *p1,
                           const lv_point_t *p2)
{
    const draw_span_t s = draw_begin(ctx->clip_area);
    s_draw_orig.draw_line(ctx, dsc, p1, p2);
    draw_end(&s, LV_PORT_DRAW_SHAPE);
}

static void wrap_draw_polygon(lv_draw_ctx_t *ctx, const lv_draw_rect_dsc_t *dsc, const lv_point_t *points,
                              uint16_t count)
{
    const draw_span_t s = draw_begin(ctx->clip_area);
    s_draw_orig.draw_polygon(ctx, dsc, points, count);
    draw_end(&s, LV_PORT_DRAW_SHAPE);
}

static lv_draw_layer_ctx_t *wrap_layer_init(lv_draw_ctx_t *ctx, lv_draw_layer_ctx_t *layer,
                                            lv_draw_layer_flags_t flags)
{
    const draw_span_t s = draw_begin(ctx->clip_area);
    lv_draw_layer_ctx_t *r = s_draw_orig.layer_init(ctx, layer, flags);
    draw_end(&s, LV_PORT_DRAW_LAYER);
    return r;
}

static void wrap_layer_adjust(lv_draw_ctx_t *ctx, lv_draw_layer_ctx_t *layer, lv_draw_layer_flags_t flags)
{
    const draw_span_t s = draw_begin(ctx->clip_area);
    s_draw_orig.layer_adjust(ctx, layer, flags);
    draw_end(&s, LV_PORT_DRAW_LAYER);
}

static void wrap_layer_blend(lv_draw_ctx_t *ctx, lv_draw_layer_ctx_t *layer, const lv_draw_img_dsc_t *dsc)
{
    const draw_span_t s = draw_begin(ctx->clip_area);
    s_draw_orig.layer_blend(ctx, layer, dsc);
    draw_end(&s, LV_PORT_DRAW_LAYER);
}

uint32_t lv_port_draw_custom_begin(void)
{
    s_draw_depth++;
    return time_us_32();
}

void lv_port_draw_custom_end(uint32_t t0)
{
    if (--s_draw_depth == 0u)
    {
        s_draw_cur[LV_PORT_DRAW_CUSTOM] += time_us_32() - t0;
    }
}

// The kinds drawn so far in this refresh, for the label wrapper's subtraction.
static uint32_t draw_cur_drawn(void)
{
    uint32_t sum = 0;
    for (unsigned k = 0; k < LV_PORT_DRAW_OTHER; k++)
    {
        sum += s_draw_cur[k];
    }
    return sum;
}

// LVGL functions that are not draw callbacks, reached through the linker instead (CMakeLists.txt,
// --wrap, dev builds only): every call from another file lands on __wrap_x, which calls __real_x.
// A call from inside the function's own file is not redirected, which none of these needs.
void __real_lv_draw_label(lv_draw_ctx_t *ctx, const lv_draw_label_dsc_t *dsc, const lv_area_t *coords,
                          const char *txt, lv_draw_label_hint_t *hint);
void __real_lv_obj_init_draw_rect_dsc(lv_obj_t *obj, uint32_t part, lv_draw_rect_dsc_t *dsc);
lv_style_value_t __real_lv_obj_get_style_prop(const lv_obj_t *obj, lv_part_t part, lv_style_prop_t prop);
void __real_lv_obj_update_layout(const lv_obj_t *obj);

static uint32_t s_draw_cur_obj_draws;
static uint32_t s_draw_cur_style_reads;
static uint32_t s_draw_cur_style_cycles; // filed as LV_PORT_DRAW_STYLE, in µs, by draw_file
static uint32_t s_cycles_per_us;

// This core's own cycle counter (each core has its DWT in its private peripheral space).
static inline uint32_t cycles_now(void)
{
    return m33_hw->dwt_cyccnt;
}

static void cycle_counter_init(void)
{
    m33_hw->demcr |= M33_DEMCR_TRCENA_BITS;
    m33_hw->dwt_cyccnt = 0;
    m33_hw->dwt_ctrl |= M33_DWT_CTRL_CYCCNTENA_BITS;
    s_cycles_per_us = clock_get_hz(clk_sys) / 1000000u;
}

// Layout is timed whole, less the style lookups inside it (those are `style`).
void __wrap_lv_obj_update_layout(const lv_obj_t *obj)
{
    if (s_draw_depth != 0u)
    {
        __real_lv_obj_update_layout(obj);
        return;
    }
    const uint32_t style0 = s_draw_cur_style_cycles;
    const uint32_t t0 = time_us_32();
    __real_lv_obj_update_layout(obj);
    const uint32_t total = time_us_32() - t0;
    const uint32_t style_us = (s_draw_cur_style_cycles - style0) / s_cycles_per_us;
    s_draw_cur[LV_PORT_DRAW_LAYOUT] += total > style_us ? total - style_us : 0u;
}

// Not counted as one draw (s_draw_depth is left alone): its glyphs are timed as text inside it, and
// whatever they took is subtracted, leaving the label's own share.
void __wrap_lv_draw_label(lv_draw_ctx_t *ctx, const lv_draw_label_dsc_t *dsc, const lv_area_t *coords,
                          const char *txt, lv_draw_label_hint_t *hint)
{
    if (s_draw_depth != 0u)
    {
        __real_lv_draw_label(ctx, dsc, coords, txt, hint); // inside another draw: part of its time
        return;
    }
    const uint32_t drawn = draw_cur_drawn();
    const uint32_t t0 = time_us_32();
    __real_lv_draw_label(ctx, dsc, coords, txt, hint);
    const uint32_t total = time_us_32() - t0;
    const uint32_t inner = draw_cur_drawn() - drawn;
    s_draw_cur[LV_PORT_DRAW_LABEL] += total > inner ? total - inner : 0u;
}

void __wrap_lv_obj_init_draw_rect_dsc(lv_obj_t *obj, uint32_t part, lv_draw_rect_dsc_t *dsc)
{
    s_draw_cur_obj_draws++;
    __real_lv_obj_init_draw_rect_dsc(obj, part, dsc);
}

lv_style_value_t __wrap_lv_obj_get_style_prop(const lv_obj_t *obj, lv_part_t part, lv_style_prop_t prop)
{
    s_draw_cur_style_reads++;
    if (s_draw_depth != 0u)
    {
        return __real_lv_obj_get_style_prop(obj, part, prop); // inside a timed draw: its time
    }
    const uint32_t c0 = cycles_now();
    const lv_style_value_t v = __real_lv_obj_get_style_prop(obj, part, prop);
    s_draw_cur_style_cycles += cycles_now() - c0;
    return v;
}

// Only callbacks the renderer actually has are wrapped: LVGL tests some for NULL before calling.
static void draw_profile_install(lv_draw_ctx_t *ctx)
{
    s_draw_orig = *ctx;
#define WRAP(field)                     \
    if (ctx->field != NULL)             \
    {                                   \
        ctx->field = wrap_##field;      \
    }
    WRAP(draw_rect)
    WRAP(draw_bg)
    WRAP(draw_letter)
    WRAP(draw_img_decoded)
    WRAP(draw_arc)
    WRAP(draw_line)
    WRAP(draw_polygon)
    WRAP(layer_init)
    WRAP(layer_adjust)
    WRAP(layer_blend)
#undef WRAP
}

// A refresh starts: whatever the last one left unfiled (one not recorded, one that drew nothing) is
// dropped.
static void draw_frame_begin(void)
{
    memset(s_draw_cur, 0, sizeof(s_draw_cur));
    s_draw_cur_masked = 0;
    s_draw_cur_obj_draws = 0;
    s_draw_cur_style_reads = 0;
    s_draw_cur_style_cycles = 0;
    s_draw_refr_t0 = time_us_32();
}

static void refr_timer_cb(lv_timer_t *timer)
{
    // Pausing the timer does not hold it during a benchmark run: LVGL resumes it on every
    // invalidation (lv_refr.c's _lv_inv_area), so a scripted touch would be drawn here, unmeasured,
    // and the benchmark's own frame would find nothing left. Every frame of a run is
    // lv_port_bench_frame's.
    if (s_bench_clock)
    {
        return;
    }
    draw_frame_begin();
    _lv_disp_refr_timer(timer);
}

// Files the refresh just finished under its range, and as the class's worst if it is.
static void draw_file(lv_port_draw_stats_t *st)
{
    const uint32_t frame_us = time_us_32() - s_draw_refr_t0;
    s_draw_cur[LV_PORT_DRAW_STYLE] = s_draw_cur_style_cycles / s_cycles_per_us;
    const uint32_t drawn = draw_cur_drawn();
    // Core 0's delivery work since the previous filed refresh: not part of this core's time, so
    // beside the kinds rather than among them. A band's tail can land in the next frame's figure.
    const uint32_t core0_total = panel_delivery_work_us();
    const uint32_t core0_us = core0_total - s_draw_core0_mark;
    s_draw_core0_mark = core0_total;
    s_draw_cur[LV_PORT_DRAW_OTHER] = frame_us > drawn ? frame_us - drawn : 0u;

    const unsigned range = frame_us > LV_PORT_RANGE_SLOW_US   ? LV_PORT_RANGE_SLOW
                           : frame_us < LV_PORT_RANGE_FAST_US ? LV_PORT_RANGE_FAST
                                                              : LV_PORT_RANGE_MID;
    lv_port_draw_range_t *r = &st->range[range];
    r->frames++;
    r->frame_us += frame_us;
    for (unsigned k = 0; k < LV_PORT_DRAW_KINDS; k++)
    {
        r->kind_us[k] += s_draw_cur[k];
    }
    r->masked_us += s_draw_cur_masked;
    r->obj_draws += s_draw_cur_obj_draws;
    r->style_reads += s_draw_cur_style_reads;
    r->core0_us += core0_us;

    if (frame_us > st->worst.frame_us)
    {
        st->worst.frame_us = frame_us;
        memcpy(st->worst.kind_us, s_draw_cur, sizeof(s_draw_cur));
        st->worst.masked_us = s_draw_cur_masked;
        st->worst.obj_draws = s_draw_cur_obj_draws;
        st->worst.style_reads = s_draw_cur_style_reads;
        st->worst.core0_us = core0_us;
    }
}

const lv_port_draw_stats_t *lv_port_draw_stats(void)
{
    return s_draw_stats;
}

// Files one completed refresh under its class (lv_port_frame_stats). The touch figures belong to the
// refresh just finished whether or not it is recorded, so they are cleared either way.
static void frame_monitor(uint32_t time_ms)
{
    const bool touched = ft6146_take_pressed_seen();
    ft6146_stats_t t;
    ft6146_get_stats(&t);
    // A Reset can drop the total below the last reading; that interval then counts as zero.
    const uint32_t touch_us = t.cpu_us_total >= s_frame_touch_cpu_us ? t.cpu_us_total - s_frame_touch_cpu_us : 0u;
    s_frame_touch_cpu_us = t.cpu_us_total;

    if (s_benching || !pod_diag_recording())
    {
        return;
    }
    const unsigned cls = touched ? LV_PORT_FRAMES_TOUCHED : LV_PORT_FRAMES_UNTOUCHED;
    draw_file(&s_draw_stats[cls]);
    frame_class_t *c = &s_frame_class[cls];
    c->frames++;
    c->sum_ms += time_ms;
    c->touch_us += touch_us;
    if (time_ms > c->max_ms)
    {
        c->max_ms = time_ms;
    }
    c->hist[time_ms < FRAME_HIST_BINS ? time_ms : FRAME_HIST_BINS - 1u]++;
}

// The smallest bin holding the pct-th percentile frame: the frame time pct% of frames did not exceed.
static uint32_t frame_percentile(const frame_class_t *c, uint32_t pct)
{
    const uint32_t rank = (c->frames * pct + 99u) / 100u; // ceil, so a lone slow frame is not hidden
    uint32_t seen = 0;
    for (uint32_t ms = 0; ms < FRAME_HIST_BINS; ms++)
    {
        seen += c->hist[ms];
        if (seen >= rank)
        {
            return ms;
        }
    }
    return FRAME_HIST_BINS - 1u;
}

void lv_port_frame_stats(lv_port_frame_stats_t out[2])
{
    for (unsigned i = 0; i < 2u; i++)
    {
        const frame_class_t *c = &s_frame_class[i];
        out[i] = (lv_port_frame_stats_t){
            .frames = c->frames,
            .avg_ms_x10 = c->frames != 0u ? c->sum_ms * 10u / c->frames : 0u,
            .p95_ms = c->frames != 0u ? frame_percentile(c, 95u) : 0u,
            .p99_ms = c->frames != 0u ? frame_percentile(c, 99u) : 0u,
            .max_ms = c->max_ms,
            .touch_us = c->touch_us,
            .total_ms = c->sum_ms,
        };
    }
}

void lv_port_frame_stats_reset(void)
{
    s_frame_class[0] = (frame_class_t){0};
    s_frame_class[1] = (frame_class_t){0};
    s_draw_stats[0] = (lv_port_draw_stats_t){0};
    s_draw_stats[1] = (lv_port_draw_stats_t){0};
}
#endif

#if defined(POD_DEV_TOOLS) || defined(POD_PERF_MONITOR)
// LVGL reports each completed refresh here, with its time in ms.
static void monitor_cb(lv_disp_drv_t *drv, uint32_t time_ms, uint32_t px)
{
    (void)drv;
    (void)px;
#ifdef POD_DEV_TOOLS
    frame_monitor(time_ms);
#endif
#ifdef POD_PERF_MONITOR
    perf_monitor(time_ms);
#endif
}
#endif

void lv_port_init(void (*beat)(void))
{
    s_beat = beat;

    co5300_init(beat);

    const co5300_area_t full = {.x1 = 0, .y1 = 0, .x2 = CO5300_WIDTH - 1, .y2 = CO5300_HEIGHT - 1};
    co5300_clear_begin(&full);
    co5300_wait();

    // The persisted value, not a constant: pod_settings.h states brightness has to be known before
    // the display comes up, which is the whole reason that record is read so early in boot. Its
    // accepted range (PANEL_BRIGHTNESS_FLOOR_PCT) is what stops a stored 0 from producing a black
    // panel indistinguishable from a dead device.
    s_applied_level = panel_level((int32_t)pod_settings()->brightness * 100);
    co5300_set_brightness_raw((uint8_t)s_applied_level);
    s_orientation = pod_settings()->orientation % 4u;

    // The last direct use of the bus from this core: from the first band on it is Core 0's, through
    // the panel delivery (display/panel_delivery.h).

    lv_init();

    lv_disp_draw_buf_init(&s_draw_buf, s_buf_a, s_buf_b, BAND_PIXELS);

    lv_disp_drv_init(&s_disp_drv);
    s_disp_drv.hor_res = CO5300_WIDTH;
    s_disp_drv.ver_res = CO5300_HEIGHT;
    s_disp_drv.draw_buf = &s_draw_buf;
    s_disp_drv.flush_cb = flush_cb;
    s_disp_drv.wait_cb = wait_cb;
    s_disp_drv.rounder_cb = round_cb;
#if defined(POD_DEV_TOOLS) || defined(POD_PERF_MONITOR)
    s_disp_drv.monitor_cb = monitor_cb;
#endif
    lv_disp_t *disp = lv_disp_drv_register(&s_disp_drv);
#ifdef POD_DEV_TOOLS
    cycle_counter_init();
    draw_profile_install(disp->driver->draw_ctx);
    lv_timer_set_cb(disp->refr_timer, refr_timer_cb);
#else
    (void)disp;
#endif

    // After the display: an input device is registered against a display, and there has to be one.
    ft6146_init(beat);
    lv_indev_drv_init(&s_indev_drv);
    s_indev_drv.type = LV_INDEV_TYPE_POINTER;
    s_indev_drv.read_cb = touch_read_cb;
    s_indev = lv_indev_drv_register(&s_indev_drv);

    // The read period is a tunable, so LV_INDEV_DEF_READ_PERIOD is only the value LVGL starts the
    // timer with. Setting it here is what makes the tunable the single source of that number
    // rather than one of two places it is spelled.
    lv_port_apply_input_tunables();
}

void lv_port_apply_input_tunables(void)
{
    if (s_indev != NULL && s_indev->driver != NULL && s_indev->driver->read_timer != NULL)
    {
        lv_timer_set_period(s_indev->driver->read_timer, input_tunables()->read_period_ms);
    }
}

void lv_port_cancel_press(void)
{
    // LVGL forgets the pressed object at its next read, sending it nothing: no release, no click. It
    // does not clear the object's PRESSED state, which the main screen reads to hold a confirmation
    // back while a finger is down, so that goes here too.
    if (s_indev == NULL)
    {
        return;
    }
    lv_obj_t *pressed = s_indev->proc.types.pointer.act_obj;
    if (pressed != NULL)
    {
        lv_obj_clear_state(pressed, LV_STATE_PRESSED);
    }
    lv_indev_reset(s_indev, NULL);
}

void lv_port_end_press(void)
{
    lv_port_cancel_press();
    if (s_indev != NULL)
    {
        // The reset leaves this flag alone, so it holds across it: the finger still down presses
        // nothing until it has been lifted.
        lv_indev_wait_release(s_indev);
    }
}

static void apply_backlight(void);

void lv_port_tick(void)
{
#ifdef POD_PERF_MONITOR
    perf_tick();
#endif
    lv_timer_handler();

    // The refresh's last band is usually still with the delivery when the handler returns; it is
    // reported ready here or at the next refresh, whichever sees it released first. Nothing waits:
    // Core 0 finishes it while this core sleeps.
    (void)flush_poll();

    apply_backlight();
}

void lv_port_render_now(void)
{
#ifdef POD_DEV_TOOLS
    draw_frame_begin(); // lv_refr_now runs the refresh without its timer
#endif
    lv_refr_now(NULL);
    // A frame is not on the panel until the delivery has sent its last band.
    delivery_drain();
    apply_backlight();
}

void lv_port_power_off(void)
{
    // Touch first, so nothing starts while the panel goes.
    ft6146_power_off();
    // From here until lv_port_power_on the bus is this core's again (display/panel_delivery.h).
    delivery_drain();
    co5300_power_off(s_beat);
}

void lv_port_power_on(void)
{
    co5300_power_on(s_beat);
    // Black before the first band: GRAM is undefined after the reset, as at boot (lv_port_init).
    const co5300_area_t full = {.x1 = 0, .y1 = 0, .x2 = CO5300_WIDTH - 1, .y2 = CO5300_HEIGHT - 1};
    co5300_clear_begin(&full);
    co5300_wait();
    // The level last applied, which the panel's reset forgot; the activity below takes it from there
    // through apply_backlight on the next tick.
    co5300_set_brightness_raw((uint8_t)s_applied_level);
    // The last direct use of the bus: from the next band on it is Core 0's again.

    ft6146_power_on(s_beat);

    lv_disp_trig_activity(NULL);
    lv_obj_invalidate(lv_scr_act());
    lv_obj_invalidate(lv_layer_top());
}

// Queued behind the bands already handed over, so the command never lands inside a pixel stream:
// the delivery sends it between transfers (display/panel_delivery.h).
static void apply_backlight(void)
{
    const pod_settings_values_t *s = pod_settings();
    int32_t user_bp = s_preview_bp;
    if (user_bp < 0)
    {
        const uint32_t timeout_ms = (uint32_t)s->idle_dim_timeout_s * 1000u;
        const bool idle = timeout_ms != 0u && lv_disp_get_inactive_time(NULL) >= timeout_ms;
        user_bp = idle ? lv_port_idle_level_bp(s->brightness, s->dim_brightness) : (int32_t)s->brightness * 100;
    }
    const uint8_t level = panel_level(user_bp);
    if (level != s_applied_level)
    {
        panel_delivery_submit_brightness(level);
        s_applied_level = level;
    }
}

void lv_port_backlight_preview(int32_t user_bp)
{
    s_preview_bp = user_bp;
}

void lv_port_set_orientation(uint8_t quarter_turns)
{
    const uint8_t q = quarter_turns % 4u;
    if (q == s_orientation)
    {
        return;
    }
    // Between refreshes, since this runs from an event handler and a refresh is one timer call:
    // no band is ever flushed half in one orientation and half in the other.
    s_orientation = q;
    lv_obj_invalidate(lv_scr_act());
    lv_obj_invalidate(lv_layer_top());
}

#ifdef POD_DEV_TOOLS
void lv_port_bench_begin(void)
{
    s_bench_now_ms = lv_port_tick_ms();
    s_bench_clock = true;
    s_bench_sample.state = LV_INDEV_STATE_RELEASED;
    s_bench_input = true;
    // Nothing renders or reads input on LVGL's own schedule while the script drives both: every
    // frame is the benchmark's (lv_port_bench_frame), every sample one per step. The refresh is held
    // in refr_timer_cb, since LVGL resumes a paused refresh timer on every invalidation.
    lv_timer_pause(s_indev_drv.read_timer);
}

void lv_port_bench_touch(bool pressed, lv_coord_t x, lv_coord_t y)
{
    s_bench_sample.point.x = x;
    s_bench_sample.point.y = y;
    s_bench_sample.state = pressed ? LV_INDEV_STATE_PRESSED : LV_INDEV_STATE_RELEASED;
}

void lv_port_bench_advance(void)
{
    s_bench_now_ms += LV_PORT_BENCH_FRAME_MS;
    // Input first, as LVGL's own order within a period would have it, then everything that runs on
    // time: animations, page refreshes, deferred calls. The refresh timer is paused, so nothing is
    // drawn here.
    lv_indev_read_timer_cb(s_indev_drv.read_timer);
    lv_timer_handler();
}

void lv_port_bench_end(void)
{
    delivery_drain();
    s_bench_sample.state = LV_INDEV_STATE_RELEASED;
    s_bench_input = false;
    // How far the run's clock got ahead of LVGL's normal one, which is the real clock plus the lead.
    const int32_t ahead = (int32_t)(s_bench_now_ms - (to_ms_since_boot(get_absolute_time()) + s_tick_lead_ms));
    if (ahead > 0)
    {
        s_tick_lead_ms += (uint32_t)ahead;
    }
    s_bench_clock = false;
    lv_timer_resume(s_indev_drv.read_timer);
}

void lv_port_bench_frame(lv_port_frame_cost_t *out)
{
    s_bench_wait_us = 0;
    s_bench_px = 0;
    const uint32_t rotate0 = panel_delivery_rotate_us();

    const uint32_t t0 = time_us_32();
    draw_frame_begin();
    s_benching = true;
    lv_refr_now(NULL);
    s_benching = false;
    // No drain: the last band goes out while the next step runs, as it does after a refresh in
    // normal use. A frame that comes along before it has gone waits for it in wait_cb, and that
    // wait is counted there.

    out->total_us = time_us_32() - t0;
    out->bus_us = s_bench_wait_us;
    out->rotate_us = panel_delivery_rotate_us() - rotate0;
    out->px = s_bench_px;
}
#endif
