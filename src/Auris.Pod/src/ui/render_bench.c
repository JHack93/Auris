#include "ui/render_bench.h"

#ifdef POD_DEV_TOOLS

#include "lvgl.h"

#include "display/co5300.h"
#include "ipc/state_mailbox.h"
#include "pod_settings.h"
#include "pod_state.h"
#include "ui/lv_port.h"
#include "ui/main_screen.h"
#include "temp_monitor.h"
#include "ui/settings_panel.h"

// Each scenario is a setup, a frame function called with an increasing index until it says there
// are no more frames, and a teardown. Every frame is forced (lv_port_bench_frame) rather than
// waiting for LVGL's refresh period, so what is measured is the COST of a frame, not a frame rate,
// and two runs of the same build do exactly the same work.
//
// All scenarios run at orientation 0 except the one that exists to measure rotation, so a Pod set
// to another orientation still produces comparable numbers. The persisted setting is not touched.

#define MAX_FRAMES 128

typedef struct
{
    const char *name;
    void (*setup)(void);
    bool (*frame)(uint16_t k); // prepares frame k; false when there are none left
    void (*teardown)(void);
} scenario_t;

// A there-and-back sweep over 2*steps-1 frames: 1, 2 .. steps .. 2, 1.
static bool sweep(uint16_t k, uint16_t steps, uint16_t *tri)
{
    const uint16_t i = (uint16_t)(k + 1u);
    if (i >= 2u * steps)
    {
        return false;
    }
    *tri = i <= steps ? i : (uint16_t)(2u * steps - i);
    return true;
}

// --- Panel slide: the settings panel from closed to open and back, as a drag moves it ----------

#define SLIDE_STEPS 30

static bool panel_frame(uint16_t k)
{
    uint16_t tri;
    if (!sweep(k, SLIDE_STEPS, &tri))
    {
        return false;
    }
    settings_panel_bench_panel_at((lv_coord_t)(-(int32_t)CO5300_HEIGHT * (SLIDE_STEPS - tri) / SLIDE_STEPS));
    return true;
}

static void panel_teardown(void)
{
    settings_panel_bench_panel_hide();
}

static void rotated_setup(void)
{
    lv_port_set_orientation(1);
}

static void rotated_teardown(void)
{
    settings_panel_bench_panel_hide();
    lv_port_set_orientation(0);
}

// --- Page slide: a settings page leaving sideways and coming back, over the live main screen -----

static void page_setup(void)
{
    settings_panel_bench_page_open();
}

static bool page_frame(uint16_t k)
{
    uint16_t tri;
    if (!sweep(k, SLIDE_STEPS, &tri))
    {
        return false;
    }
    settings_panel_bench_page_at((lv_coord_t)((int32_t)CO5300_WIDTH * tri / SLIDE_STEPS));
    return true;
}

static void page_teardown(void)
{
    settings_panel_bench_page_close();
}

// The same slide as it happens in use: a page always opens from the settings panel, so what it
// uncovers is the open panel with its buttons, and the main screen is not drawn at all. Added after
// the baseline; "Page slide" above is kept unchanged so its numbers stay comparable.
static void page_over_panel_setup(void)
{
    settings_panel_bench_panel_at(0);
    settings_panel_bench_page_open();
}

static void page_over_panel_teardown(void)
{
    settings_panel_bench_page_close();
    settings_panel_bench_panel_hide();
}

// --- Arc sweep: the volume arc 0 -> 100 -> 0 in 2% steps, the everyday case ------------------------

#define ARC_STEPS 50

static void arc_setup(void)
{
    main_screen_bench_set_volume(0);
}

static bool arc_frame(uint16_t k)
{
    uint16_t tri;
    if (!sweep(k, ARC_STEPS, &tri))
    {
        return false;
    }
    main_screen_bench_set_volume((uint16_t)(tri * 100u / ARC_STEPS));
    return true;
}

static void arc_teardown(void)
{
    main_screen_bench_set_volume(50);
}

// --- Full redraw: the whole main screen, nothing moving - pure rasterization cost ----------------

#define REDRAW_FRAMES 30

static bool redraw_frame(uint16_t k)
{
    if (k >= REDRAW_FRAMES)
    {
        return false;
    }
    lv_obj_invalidate(lv_scr_act());
    return true;
}

static void nothing(void)
{
}

static const scenario_t s_scenarios[] = {
    {"Panel slide", nothing, panel_frame, panel_teardown},
    {"Panel slide 90", rotated_setup, panel_frame, rotated_teardown},
    {"Page slide", page_setup, page_frame, page_teardown},
    {"Arc sweep", arc_setup, arc_frame, arc_teardown},
    {"Full redraw", nothing, redraw_frame, nothing},
    // Appended, never inserted: existing scenarios keep their order and their baseline.
    {"Page over panel", page_over_panel_setup, page_frame, page_over_panel_teardown},
};
#define SCENARIO_COUNT (sizeof(s_scenarios) / sizeof(s_scenarios[0]))

// ---------------------------------------------------------------------------------------------

typedef enum
{
    PHASE_IDLE = 0,
    PHASE_SETUP,
    PHASE_FRAMES,
    PHASE_TEARDOWN,
} phase_t;

static phase_t s_phase;
static uint8_t s_scenario;
static uint16_t s_k;
static lv_obj_t *s_blocker;

static uint32_t s_frame_us[MAX_FRAMES];
static uint16_t s_frames;
static uint64_t s_sum_bus;
static uint64_t s_sum_rotate;
static uint64_t s_sum_px;
static int32_t s_sum_temp_dc;
static int16_t s_peak_temp_dc;

static render_bench_result_t s_results[SCENARIO_COUNT];
static uint8_t s_result_count;

static bool s_service_at_start;
static bool s_service_at_end;

static bool service_connected(void)
{
    pod_render_state_event_t s;
    pod_state_mailbox_read(&s);
    return (pod_link_state_t)s.link_state == POD_LINK_ACTIVE;
}

// A frame rendered and thrown away: absorbs whatever a setup or teardown invalidated, so the first
// measured frame of a scenario carries only its own work.
static void settle(void)
{
    lv_port_frame_cost_t discard;
    lv_port_bench_frame(&discard);
}

static void record(const lv_port_frame_cost_t *c)
{
    if (s_frames < MAX_FRAMES)
    {
        s_frame_us[s_frames++] = c->total_us;
        s_sum_bus += c->bus_us;
        s_sum_rotate += c->rotate_us;
        s_sum_px += c->px;

        // A fresh reading per frame, taken after the frame has been timed so it never counts
        // against it. 8 conversions (~16 µs) keep a single reading's noise to a few tenths; the
        // scenario's average then combines 30-99 of them.
        const int16_t t = temp_monitor_read_dc(8);
        s_sum_temp_dc += t;
        if (s_frames == 1u || t > s_peak_temp_dc)
        {
            s_peak_temp_dc = t;
        }
    }
}

static void finish_scenario(void)
{
    render_bench_result_t *r = &s_results[s_result_count++];
    *r = (render_bench_result_t){.name = s_scenarios[s_scenario].name, .frames = s_frames};
    if (s_frames == 0u)
    {
        return;
    }

    // Insertion sort: at most MAX_FRAMES entries, once per scenario.
    uint64_t sum = 0;
    for (uint16_t i = 1; i < s_frames; i++)
    {
        const uint32_t v = s_frame_us[i];
        int32_t j = (int32_t)i - 1;
        while (j >= 0 && s_frame_us[j] > v)
        {
            s_frame_us[j + 1] = s_frame_us[j];
            j--;
        }
        s_frame_us[j + 1] = v;
    }
    for (uint16_t i = 0; i < s_frames; i++)
    {
        sum += s_frame_us[i];
    }

    // Nearest-rank 95th percentile.
    uint16_t p95 = (uint16_t)((s_frames * 95u + 99u) / 100u);
    p95 = p95 == 0u ? 0u : (uint16_t)(p95 - 1u);

    r->min_us = s_frame_us[0];
    r->max_us = s_frame_us[s_frames - 1u];
    r->p95_us = s_frame_us[p95];
    r->avg_us = (uint32_t)(sum / s_frames);
    r->bus_us = (uint32_t)(s_sum_bus / s_frames);
    r->rotate_us = (uint32_t)(s_sum_rotate / s_frames);
    r->px = (uint32_t)(s_sum_px / s_frames);
    r->temp_avg_dc = (int16_t)(s_sum_temp_dc / (int32_t)s_frames);
    r->temp_peak_dc = s_peak_temp_dc;
    // Rotation runs on Core 0 alongside the drawing (display/panel_delivery.h), so only this core's
    // wait for the delivery comes off the frame; rotate is reported beside it, not subtracted.
    r->draw_us = r->avg_us > r->bus_us ? r->avg_us - r->bus_us : 0u;
}

void render_bench_start(void)
{
    if (s_phase != PHASE_IDLE)
    {
        return;
    }
    s_result_count = 0;
    s_scenario = 0;
    s_phase = PHASE_SETUP;
    s_service_at_start = service_connected();

    // Swallows every touch for the duration, above everything else: nothing the user does may
    // change what is being measured, and no gesture may produce intent while the screen is held.
    s_blocker = lv_obj_create(lv_layer_sys());
    lv_obj_remove_style_all(s_blocker);
    lv_obj_set_size(s_blocker, CO5300_WIDTH, CO5300_HEIGHT);
    lv_obj_add_flag(s_blocker, LV_OBJ_FLAG_CLICKABLE);

    main_screen_bench_hold(true);
    main_screen_bench_set_volume(50);
    lv_port_set_orientation(0);
}

bool render_bench_running(void)
{
    return s_phase != PHASE_IDLE;
}

void render_bench_step(void)
{
    const scenario_t *s = &s_scenarios[s_scenario];

    switch (s_phase)
    {
    case PHASE_IDLE:
        return;

    case PHASE_SETUP:
        s_frames = 0;
        s_sum_bus = 0;
        s_sum_rotate = 0;
        s_sum_px = 0;
        s_sum_temp_dc = 0;
        s_peak_temp_dc = 0;
        s_k = 0;
        s->setup();
        settle();
        s_phase = PHASE_FRAMES;
        return;

    case PHASE_FRAMES:
        if (s->frame(s_k))
        {
            lv_port_frame_cost_t cost;
            lv_port_bench_frame(&cost);
            record(&cost);
            s_k++;
            return;
        }
        s_phase = PHASE_TEARDOWN;
        return;

    case PHASE_TEARDOWN:
        s->teardown();
        settle();
        finish_scenario();
        if (++s_scenario < SCENARIO_COUNT)
        {
            s_phase = PHASE_SETUP;
            return;
        }
        break;
    }

    // Done: give the screen back, then show what was measured.
    s_phase = PHASE_IDLE;
    s_service_at_end = service_connected();
    lv_obj_del(s_blocker);
    s_blocker = NULL;
    lv_port_set_orientation(pod_settings()->orientation % 4u);
    main_screen_bench_hold(false);
    settings_panel_bench_show_results();
}

render_bench_service_t render_bench_service(void)
{
    if (s_service_at_start != s_service_at_end)
    {
        return RENDER_BENCH_SERVICE_CHANGED;
    }
    return s_service_at_start ? RENDER_BENCH_SERVICE_YES : RENDER_BENCH_SERVICE_NO;
}

uint8_t render_bench_result_count(void)
{
    return s_result_count;
}

const render_bench_result_t *render_bench_result(uint8_t index)
{
    return index < s_result_count ? &s_results[index] : NULL;
}

#endif
