#include "ui/lv_port.h"

#include "lvgl.h"
#include "pico/time.h"

#include "display/co5300.h"
#include "pod_settings.h"
#include "touch/ft6146.h"
#include "ui/input_tunables.h"

// Band height, in lines. 28 rather than the vendor LVGL port's 1/8 screen (58 lines), for the
// reason docs/pod/04-display-rendering.md §4.2 gives: the bus is not the bottleneck here, so buffer size should be chosen
// against the SRAM budget rather than against throughput. Two buffers of 28 lines cost 51 KB
// against the ~60-80 KB docs/pod/04-display-rendering.md §4.2 asks the pair to stay inside; 1/8 would have cost 106 KB.
//
// Even on purpose. The panel addresses in 2-pixel units, so round_cb below snaps every area
// outward to even/odd; an odd band height would make LVGL shrink its own chunking to compensate
// (get_max_row in lv_refr.c does handle it, correctly, but there is no reason to make it work).
#define BAND_LINES 28

#define BAND_PIXELS ((uint32_t)CO5300_WIDTH * BAND_LINES)

// Two buffers so a band rasterizes while the previous one is still being DMA'd out (docs/pod/04-display-rendering.md §4.2). The
// overlap is what flush_cb's wait-at-entry below exists to produce; with one buffer both would
// serialize and the second buffer's 26 KB would be the only thing bought.
// Word-aligned: the rotation reads them 32 bits at a time (transpose_band).
static lv_color_t s_buf_a[BAND_PIXELS] __attribute__((aligned(4)));
static lv_color_t s_buf_b[BAND_PIXELS] __attribute__((aligned(4)));

static lv_disp_draw_buf_t s_draw_buf;
static lv_disp_drv_t s_disp_drv;
static lv_indev_drv_t s_indev_drv;

// Software rotation (lv_port_set_orientation). LVGL v8's own sw_rotate is not usable here, for two
// reasons read from lv_refr.c rather than assumed:
//
//   - its 90/270 path flushes out of one temporary buffer chunk after chunk, relying on each flush
//     having finished with it; this flush_cb reports ready while its DMA is still reading, so the
//     next chunk would overwrite pixels in flight;
//   - its chunk heights come from LV_DISP_ROT_MAX_BUF / width, which is odd for most widths and so
//     breaks the panel's 2-pixel addressing (docs/pod/04-display-rendering.md §4.3) on every chunk after the first.
//
// So LVGL renders the logical, unrotated frame and flush_cb transposes each band itself, into two
// band-sized buffers of its own used alternately — one being filled while the other is on the bus.
//
// Band-sized, not small chunks (2026-09-28, render benchmark item 3): a rotated band is still one
// rectangle on the panel, so it goes out as one transfer that runs while LVGL draws the next band,
// exactly as at 0°. The earlier 4 KB chunks could only hide each transfer behind the next chunk's
// transpose, and at 200 MHz with a 50 MHz bus the transpose became the shorter of the two: ~4 ms of
// every 90° frame was spent waiting on the bus. 2 x 26 KB of RAM buys that back.
static uint8_t s_orientation;

static lv_color_t s_rot_buf[2][BAND_PIXELS] __attribute__((aligned(4)));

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

// Wait for the PREVIOUS transfer, start this one, and tell LVGL the buffer is free immediately.
//
// The ordering is the whole design. Waiting at entry rather than at exit means the DMA of band N
// runs while LVGL rasterizes band N+1 into the other buffer, which is what docs/pod/04-display-rendering.md §4.2's double-buffering
// is for. Reporting ready straight after the DMA is kicked is safe *because* there are two buffers:
// LVGL draws into the other one next, and by the time it comes back to this one its transfer has
// been waited on at the top of the following flush.
//
// With a single buffer this would be a use-after-free of the pixels being transmitted. If the
// buffer count ever drops to one, this function must wait at exit instead.
// The rotated paths below keep docs/pod/04-display-rendering.md §4.3's 2-pixel alignment by construction rather than by rounding:
// the panel is 466 wide (even), so mirroring an even coordinate gives an odd one and vice versa,
// and a rounded band is an even number of pixels each way. They also keep the overlap flush_cb
// exists for — a band is transposed into one buffer while the previous one is still on the bus
// from the other, and LVGL draws the next band while this one goes out.
#define N ((lv_coord_t)CO5300_WIDTH)

// The render benchmark's counters (lv_port_bench_frame). They exist in dev builds only; elsewhere
// the macros vanish, so the normal flush path carries no trace of them.
#ifdef POD_DEV_TOOLS
static uint32_t s_bench_bus_us;
static uint32_t s_bench_rotate_us;
static uint32_t s_bench_px;
#define BENCH_T0() const uint32_t bench_t0 = time_us_32()
#define BENCH_ADD(acc) ((acc) += time_us_32() - bench_t0)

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
static uint32_t s_frame_touch_cpu_us; // the driver's CPU total at the previous refresh
static bool s_benching;               // the benchmark's frames are its own to measure
#else
#define BENCH_T0() ((void)0)
#define BENCH_ADD(acc) ((void)0)
#endif

static void flush_window(lv_coord_t x1, lv_coord_t y1, lv_coord_t x2, lv_coord_t y2, const lv_color_t *pixels)
{
    const co5300_area_t window = {.x1 = (uint16_t)x1, .y1 = (uint16_t)y1, .x2 = (uint16_t)x2, .y2 = (uint16_t)y2};

    BENCH_T0();
    co5300_wait();
    BENCH_ADD(s_bench_bus_us);
    // Byte order is LVGL's job, not ours: LV_COLOR_16_SWAP=1 in lv_conf.h means lv_color_t already
    // holds RGB565 with the bytes in the order the panel reads them (docs/pod/04-display-rendering.md §4.9). Nothing is reordered
    // here, and nothing below here reorders either — co5300_flush_begin says so explicitly.
    co5300_flush_begin(&window, (const uint16_t *)pixels);
}

// The transpose, 2 x 2 pixels at a time: two 32-bit reads (a pixel pair from each of two source
// rows) become two 32-bit writes (a pixel pair in each of two destination rows), four pixels for
// four memory accesses where the per-pixel loop needed eight (render benchmark item 3, step B).
//
// It needs w and h even and both buffers word-aligned. The rounder guarantees the first — every
// flushed area is snapped to the panel's even/odd addressing (round_cb, docs/pod/04-display-rendering.md §4.3) — and the buffer
// declarations the second; anything else takes the per-pixel path, which is kept for exactly that.
//
// Checked on the host against the per-pixel loop, 2026-09-28: every even w 2..466 and h 2..28, both
// quarter turns, random pixels, identical output and nothing written past the band.
//
// dst row r (a physical row) is source column r read bottom to top when clockwise, and source
// column w-1-r read top to bottom when not. Little-endian: the low half of a word is the pixel at
// the lower address.
static void transpose_band(lv_color_t *dst, const lv_color_t *src, lv_coord_t w, lv_coord_t h, bool clockwise)
{
    if (((w | h) & 1) != 0 || (((uintptr_t)dst | (uintptr_t)src) & 3u) != 0u)
    {
        for (lv_coord_t r = 0; r < w; r++)
        {
            const lv_coord_t col = clockwise ? r : (lv_coord_t)(w - 1 - r);
            lv_color_t *out = &dst[r * h];
            for (lv_coord_t j = 0; j < h; j++)
            {
                const lv_coord_t row = clockwise ? (lv_coord_t)(h - 1 - j) : j;
                out[j] = src[row * w + col];
            }
        }
        return;
    }

    const uint32_t *s = (const uint32_t *)src;
    uint32_t *d = (uint32_t *)dst;
    const int32_t w2 = w / 2; // source row stride, in words
    const int32_t h2 = h / 2; // destination row stride, in words

    for (int32_t r = 0; r < w; r += 2)
    {
        uint32_t *out0 = &d[(r * h) / 2];
        uint32_t *out1 = out0 + h2;
        if (clockwise)
        {
            // Source rows h-1-j and h-2-j, columns r and r+1.
            const uint32_t *a = &s[((h - 1) * w + r) / 2];
            for (int32_t j = 0; j < h; j += 2)
            {
                const uint32_t lo = *a;        // row h-1-j: column r low, r+1 high
                const uint32_t hi = *(a - w2); // row h-2-j
                *out0++ = (lo & 0xFFFFu) | (hi << 16);
                *out1++ = (lo >> 16) | (hi & 0xFFFF0000u);
                a -= 2 * w2;
            }
        }
        else
        {
            // Source rows j and j+1, columns w-2-r and w-1-r.
            const uint32_t *a = &s[(w - 2 - r) / 2];
            for (int32_t j = 0; j < h; j += 2)
            {
                const uint32_t c = *a;        // row j: column w-2-r low, w-1-r high
                const uint32_t e = *(a + w2); // row j+1
                *out0++ = (c >> 16) | (e & 0xFFFF0000u);
                *out1++ = (c & 0xFFFFu) | (e << 16);
                a += 2 * w2;
            }
        }
    }
}

// A quarter turn either way. The logical band is W x H; physically it is H wide and W tall — one
// rectangle — so it is transposed whole and goes out as one transfer: each physical row is a
// logical column, read top to bottom (q=1, content turned clockwise) or bottom to top (q=3).
static void flush_quarter(const lv_area_t *area, const lv_color_t *src, bool clockwise)
{
    const lv_coord_t w = lv_area_get_width(area);
    const lv_coord_t h = lv_area_get_height(area);

    // Static, not reset per call: the previous band is still on the bus from the other buffer, so
    // the alternation has to carry across flushes.
    static unsigned which;
    lv_color_t *dst = s_rot_buf[which];

    // Safe to overwrite: the transfer that last read this buffer was two bands ago, and the one
    // after it was only started once flush_window had waited for it.
    BENCH_T0();
    transpose_band(dst, src, w, h, clockwise);
    BENCH_ADD(s_bench_rotate_us);

    if (clockwise)
    {
        // (x, y) -> (N-1-y, x)
        flush_window(N - 1 - area->y2, area->x1, N - 1 - area->y1, area->x2, dst);
    }
    else
    {
        // (x, y) -> (y, N-1-x)
        flush_window(area->y1, N - 1 - area->x2, area->y2, N - 1 - area->x1, dst);
    }
    which ^= 1u;
}

static void flush_cb(lv_disp_drv_t *drv, const lv_area_t *area, lv_color_t *pixels)
{
    if (s_beat != NULL)
    {
        s_beat();
    }
#ifdef POD_DEV_TOOLS
    s_bench_px += (uint32_t)lv_area_get_width(area) * (uint32_t)lv_area_get_height(area);
#endif

    switch (s_orientation)
    {
    case 1:
        flush_quarter(area, pixels, true);
        break;

    case 2:
    {
        // (x, y) -> (N-1-x, N-1-y): the band turned upside down is the same pixels in reverse
        // order, so it is reversed in place. LVGL has finished drawing into it by now.
        const uint32_t count = (uint32_t)lv_area_get_width(area) * (uint32_t)lv_area_get_height(area);
        BENCH_T0();
        for (uint32_t i = 0, j = count - 1u; i < j; i++, j--)
        {
            const lv_color_t t = pixels[i];
            pixels[i] = pixels[j];
            pixels[j] = t;
        }
        BENCH_ADD(s_bench_rotate_us);
        flush_window(N - 1 - area->x2, N - 1 - area->y2, N - 1 - area->x1, N - 1 - area->y1, pixels);
        break;
    }

    case 3:
        flush_quarter(area, pixels, false);
        break;

    default:
        flush_window(area->x1, area->y1, area->x2, area->y2, pixels);
        break;
    }

    // The rotated quarter turns leave only their own buffers on the bus, never LVGL's, so reporting
    // ready immediately is safe on every path — see the note above flush_cb for the unrotated one.
    lv_disp_flush_ready(drv);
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
static void touch_read_cb(lv_indev_drv_t *drv, lv_indev_data_t *data)
{
    (void)drv;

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
    frame_class_t *c = &s_frame_class[touched ? LV_PORT_FRAMES_TOUCHED : LV_PORT_FRAMES_UNTOUCHED];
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

    lv_init();

    lv_disp_draw_buf_init(&s_draw_buf, s_buf_a, s_buf_b, BAND_PIXELS);

    lv_disp_drv_init(&s_disp_drv);
    s_disp_drv.hor_res = CO5300_WIDTH;
    s_disp_drv.ver_res = CO5300_HEIGHT;
    s_disp_drv.draw_buf = &s_draw_buf;
    s_disp_drv.flush_cb = flush_cb;
    s_disp_drv.rounder_cb = round_cb;
#if defined(POD_DEV_TOOLS) || defined(POD_PERF_MONITOR)
    s_disp_drv.monitor_cb = monitor_cb;
#endif
    lv_disp_drv_register(&s_disp_drv);

    // After the display: an input device is registered against a display, and there has to be one.
    ft6146_init(beat);
    lv_indev_drv_init(&s_indev_drv);
    s_indev_drv.type = LV_INDEV_TYPE_POINTER;
    s_indev_drv.read_cb = touch_read_cb;
    lv_indev_t *indev = lv_indev_drv_register(&s_indev_drv);

    // The read period is a tunable, so LV_INDEV_DEF_READ_PERIOD is only the value LVGL starts the
    // timer with. Setting it here is what makes the tunable the single source of that number
    // rather than one of two places it is spelled.
    if (indev != NULL && indev->driver != NULL && indev->driver->read_timer != NULL)
    {
        lv_timer_set_period(indev->driver->read_timer, input_tunables()->read_period_ms);
    }
}

static void apply_backlight(void);

void lv_port_tick(void)
{
#ifdef POD_PERF_MONITOR
    perf_tick();
#endif
    lv_timer_handler();

    // Drains whatever the last flush left in flight, so chip select is released before this core
    // goes back to sleep. flush_cb deliberately does not wait at exit — that is what produces the
    // overlap — which leaves exactly one transfer outstanding when the handler returns.
    co5300_wait();

    apply_backlight();
}

void lv_port_render_now(void)
{
    lv_refr_now(NULL);
    // The last band is still on the bus when LVGL returns (flush_cb does not wait at exit), and a
    // frame is not on the panel until it has gone out.
    co5300_wait();
    apply_backlight();
}

// Must run with the bus idle: a brightness command sent during a band would land in the middle of
// its pixel stream.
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
        co5300_set_brightness_raw(level);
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
void lv_port_bench_frame(lv_port_frame_cost_t *out)
{
    s_bench_bus_us = 0;
    s_bench_rotate_us = 0;
    s_bench_px = 0;

    const uint32_t t0 = time_us_32();
    s_benching = true;
    lv_refr_now(NULL);
    s_benching = false;
    // The last band is still on the bus when LVGL returns (flush_cb does not wait at exit), and a
    // frame is not on the panel until it has gone out, so that wait belongs to this frame.
    const uint32_t tail = time_us_32();
    co5300_wait();
    s_bench_bus_us += time_us_32() - tail;

    out->total_us = time_us_32() - t0;
    out->bus_us = s_bench_bus_us;
    out->rotate_us = s_bench_rotate_us;
    out->px = s_bench_px;
}
#endif
