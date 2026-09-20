#include "ui/lv_port.h"

#include "lvgl.h"

#include "display/co5300.h"
#include "pod_settings.h"
#include "touch/ft6146.h"
#include "ui/input_tunables.h"

// Band height, in lines. 28 rather than the vendor LVGL port's 1/8 screen (58 lines), for the
// reason CLAUDE.md §4.2 gives: the bus is not the bottleneck here, so buffer size should be chosen
// against the SRAM budget rather than against throughput. Two buffers of 28 lines cost 51 KB
// against the ~60-80 KB §4.2 asks the pair to stay inside; 1/8 would have cost 106 KB.
//
// Even on purpose. The panel addresses in 2-pixel units, so round_cb below snaps every area
// outward to even/odd; an odd band height would make LVGL shrink its own chunking to compensate
// (get_max_row in lv_refr.c does handle it, correctly, but there is no reason to make it work).
#define BAND_LINES 28

#define BAND_PIXELS ((uint32_t)CO5300_WIDTH * BAND_LINES)

// Two buffers so a band rasterizes while the previous one is still being DMA'd out (§4.2). The
// overlap is what flush_cb's wait-at-entry below exists to produce; with one buffer both would
// serialize and the second buffer's 26 KB would be the only thing bought.
static lv_color_t s_buf_a[BAND_PIXELS];
static lv_color_t s_buf_b[BAND_PIXELS];

static lv_disp_draw_buf_t s_draw_buf;
static lv_disp_drv_t s_disp_drv;
static lv_indev_drv_t s_indev_drv;

// Kept past init for §3.4's rule rather than for panel bring-up alone: the shared watchdog pets
// only when BOTH cores have advanced, and it cannot tell a core asleep inside a long routine from
// a wedged one. lv_timer_handler() is exactly such a routine — one call rasterizes and flushes
// every invalidated band, and a full-screen repaint is 17 of them — so this core can be inside it
// for far longer than one loop iteration. Beating per band bounds that by a band, not by a frame.
//
// This is the same lesson the 4.9 s simulated drag taught on hardware, arriving through the UI
// that replaced it.
static void (*s_beat)(void);

// The panel's write window is addressed in 2-pixel units: x1/y1 even, x2/y2 odd. A real CO5300
// addressing requirement, not LVGL boilerplate (§4.3), and the same rule co5300_area_is_aligned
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
// runs while LVGL rasterizes band N+1 into the other buffer, which is what §4.2's double-buffering
// is for. Reporting ready straight after the DMA is kicked is safe *because* there are two buffers:
// LVGL draws into the other one next, and by the time it comes back to this one its transfer has
// been waited on at the top of the following flush.
//
// With a single buffer this would be a use-after-free of the pixels being transmitted. If the
// buffer count ever drops to one, this function must wait at exit instead.
static void flush_cb(lv_disp_drv_t *drv, const lv_area_t *area, lv_color_t *pixels)
{
    if (s_beat != NULL)
    {
        s_beat();
    }

    co5300_wait();

    const co5300_area_t window = {
        .x1 = (uint16_t)area->x1,
        .y1 = (uint16_t)area->y1,
        .x2 = (uint16_t)area->x2,
        .y2 = (uint16_t)area->y2,
    };

    // Byte order is LVGL's job, not ours: LV_COLOR_16_SWAP=1 in lv_conf.h means lv_color_t already
    // holds RGB565 with the bytes in the order the panel reads them (§4.9). Nothing is reordered
    // here, and nothing below here reorders either — co5300_flush_begin says so explicitly.
    co5300_flush_begin(&window, (const uint16_t *)pixels);

    lv_disp_flush_ready(drv);
}

// LVGL calls this on its own timer (LV_INDEV_DEF_READ_PERIOD, 30 ms). That is a periodic function
// CALL, not a periodic bus read: ft6146_get_point touches I2C only when the controller has raised
// its interrupt. §5.1 records this as the accepted reading of root CLAUDE.md §4.1, which is about
// not re-querying state on a timer rather than about how a library schedules its callbacks — and
// notes that a fully IRQ-driven lv_indev_read() would be more plumbing for marginal benefit.
static void touch_read_cb(lv_indev_drv_t *drv, lv_indev_data_t *data)
{
    (void)drv;

    uint16_t x = 0;
    uint16_t y = 0;
    const bool pressed = ft6146_get_point(&x, &y);

    data->point.x = (lv_coord_t)x;
    data->point.y = (lv_coord_t)y;
    data->state = pressed ? LV_INDEV_STATE_PRESSED : LV_INDEV_STATE_RELEASED;
}

void lv_port_init(void (*beat)(void))
{
    s_beat = beat;

    co5300_init(beat);

    const co5300_area_t full = {.x1 = 0, .y1 = 0, .x2 = CO5300_WIDTH - 1, .y2 = CO5300_HEIGHT - 1};
    co5300_clear_begin(&full);
    co5300_wait();

    // The persisted value, not a constant: pod_settings.h states brightness has to be known before
    // the display comes up, which is the whole reason that record is read so early in boot. Its
    // floor of 5 is what stops a stored 0 from producing a black panel indistinguishable from a
    // dead device.
    co5300_set_brightness(pod_settings()->brightness);

    lv_init();

    lv_disp_draw_buf_init(&s_draw_buf, s_buf_a, s_buf_b, BAND_PIXELS);

    lv_disp_drv_init(&s_disp_drv);
    s_disp_drv.hor_res = CO5300_WIDTH;
    s_disp_drv.ver_res = CO5300_HEIGHT;
    s_disp_drv.draw_buf = &s_draw_buf;
    s_disp_drv.flush_cb = flush_cb;
    s_disp_drv.rounder_cb = round_cb;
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

void lv_port_tick(void)
{
    lv_timer_handler();

    // Drains whatever the last flush left in flight, so chip select is released before this core
    // goes back to sleep. flush_cb deliberately does not wait at exit — that is what produces the
    // overlap — which leaves exactly one transfer outstanding when the handler returns.
    co5300_wait();
}
