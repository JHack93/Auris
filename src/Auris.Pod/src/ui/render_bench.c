#include "ui/render_bench.h"

#ifdef POD_DEV_TOOLS

#include "lvgl.h"

#include "ipc/state_mailbox.h"
#include "pod_settings.h"
#include "pod_state.h"
#include "temp_monitor.h"
#include "ui/i18n.h"
#include "ui/lv_port.h"
#include "ui/main_screen.h"
#include "ui/settings_panel.h"

// Each scenario is a script of what a finger does — press, move, hold, release — and of waiting for
// what that set off to finish. The script runs one frame per step through the real touch path
// (lv_port_bench_touch): the same handlers, release rules and momentum a real finger meets, so the
// scenarios measure what the Pod actually draws. LVGL runs on the benchmark's own clock, advanced by
// one fixed step per frame (lv_port_bench_advance), and every frame is forced (lv_port_bench_frame)
// rather than waiting for LVGL's refresh period: what is measured is the COST of a frame, not a
// frame rate, and two runs of the same build do exactly the same work.
//
// Every scenario starts from the same place — the bare main screen, held, at orientation 0, with
// the settings below — and ends there. The user's settings are put back when the run ends, and
// nothing is committed to flash meanwhile (settings_panel.c's panel_settled).

// The settings every scenario starts from. English, the first language, so text lays out the same.
#define BENCH_BRIGHTNESS 80u
#define BENCH_DIM 50u
#define BENCH_TIMEOUT_S 30u

// ---------------------------------------------------------------------------------------------
// The script
// ---------------------------------------------------------------------------------------------

// Where a finger goes.
typedef enum
{
    AT_XY = 0, // a fixed point on the logical screen
    AT_ARC,    // the volume arc where it means `a` percent
    AT_UI,     // a panel, hub or page control (settings_bench_target_t), `a` percent along a slider
} at_kind_t;

typedef struct
{
    uint8_t kind;
    uint8_t target;
    int16_t a;
    int16_t b;
} at_t;

typedef enum
{
    OP_PRESS = 0, // finger down at `at`: one frame
    OP_MOVE,      // to `at` over `frames` frames, along the arc when both ends are on it
    OP_HOLD,      // `frames` frames still — a finger that stops before lifting does not fling
    OP_RELEASE,   // finger up where it is: one frame
    OP_WAIT,      // `frames` frames with nothing touched: what a page does on its own
    OP_SETTLE,    // until nothing moves or draws (SETTLE_MAX at most)
    OP_SCROLL,    // the open page, to its other end and back, if it scrolls
} op_t;

typedef struct
{
    uint8_t op;
    uint8_t frames;
    at_t at;
} step_t;

#define XY(x, y) {AT_XY, 0, (x), (y)}
#define ARC(pct) {AT_ARC, 0, (pct), 0}
#define UI(t) {AT_UI, (t), 0, 0}
#define SLIDER(t, pct) {AT_UI, (t), (pct), 0}

// Variadic, so a target written with braces passes through another macro intact.
#define PRESS(...) {OP_PRESS, 1, __VA_ARGS__}
#define MOVE(n, ...) {OP_MOVE, (n), __VA_ARGS__}
#define HOLD(n) {OP_HOLD, (n), XY(0, 0)}
#define RELEASE {OP_RELEASE, 1, XY(0, 0)}
#define WAIT(n) {OP_WAIT, (n), XY(0, 0)}
#define SETTLE {OP_SETTLE, 0, XY(0, 0)}
#define SCROLL {OP_SCROLL, 0, XY(0, 0)}

// What a user does, as gestures. Coordinates are the logical 466 × 466 screen; a frame is 16 ms of
// the benchmark's clock, so a move over n frames takes n × 16 ms.
#define TAP(...) PRESS(__VA_ARGS__), HOLD(2), RELEASE, SETTLE
// From the mute area downward, 300 px in 224 ms: a pull that opens the panel (main_screen.c).
#define OPEN_PANEL PRESS(XY(233, 150)), MOVE(14, XY(233, 450)), RELEASE, SETTLE
// Upward over the open panel, its list at its end: the panel leaves (apply_panel_step).
#define CLOSE_PANEL PRESS(XY(233, 330)), MOVE(10, XY(233, 30)), RELEASE, SETTLE
// Sideways from the right edge, clear of every page's sliders and entries: the page leaves.
#define SWIPE_AWAY PRESS(XY(420, 233)), MOVE(8, XY(120, 233)), RELEASE, SETTLE

// How long a dev page is watched once open: its refresh runs every 250 ms, SYSTEM's chip reads
// every second.
#define LIVE_FRAMES 63

typedef struct
{
    const char *name;
    render_bench_bundle_id_t bundle;
    const step_t *steps;
    uint8_t step_count;
} scenario_t;

// --- Normal: what a release build does ---------------------------------------------------------

static const step_t s_volume[] = {
    PRESS(ARC(50)), MOVE(20, ARC(90)), MOVE(40, ARC(10)), MOVE(20, ARC(50)), RELEASE, SETTLE,
};

static const step_t s_mute[] = {
    TAP(XY(233, 233)),
    TAP(XY(233, 233)),
};

static const step_t s_panel[] = {
    OPEN_PANEL,
    CLOSE_PANEL,
};

static const step_t s_brightness[] = {
    OPEN_PANEL,
    TAP(UI(SETTINGS_BENCH_DISPLAY)),
    SCROLL,
    PRESS(SLIDER(SETTINGS_BENCH_SLIDER_BRIGHTNESS, BENCH_BRIGHTNESS)),
    MOVE(20, SLIDER(SETTINGS_BENCH_SLIDER_BRIGHTNESS, 20)),
    MOVE(20, SLIDER(SETTINGS_BENCH_SLIDER_BRIGHTNESS, BENCH_BRIGHTNESS)),
    RELEASE,
    SETTLE,
    SWIPE_AWAY,
    CLOSE_PANEL,
};

// Two taps on the other entry: to the other language, and back again.
static const step_t s_language[] = {
    OPEN_PANEL,
    TAP(UI(SETTINGS_BENCH_LANGUAGE)),
    SCROLL,
    TAP(UI(SETTINGS_BENCH_LANGUAGE_OTHER)),
    TAP(UI(SETTINGS_BENCH_LANGUAGE_OTHER)),
    SWIPE_AWAY,
    CLOSE_PANEL,
};

static const step_t s_info[] = {
    OPEN_PANEL,
    TAP(UI(SETTINGS_BENCH_INFO)),
    SCROLL,
    SWIPE_AWAY,
    CLOSE_PANEL,
};

// Four quarter turns, back to where it started; each repaints the whole screen through Core 0's
// rotation (docs/pod/04-display-rendering.md §4.12).
static const step_t s_rotate[] = {
    OPEN_PANEL,
    TAP(UI(SETTINGS_BENCH_ROTATE)),
    TAP(UI(SETTINGS_BENCH_ROTATE)),
    TAP(UI(SETTINGS_BENCH_ROTATE)),
    TAP(UI(SETTINGS_BENCH_ROTATE)),
    CLOSE_PANEL,
};

// --- Dev: the Dev Tools --------------------------------------------------------------------------

static const step_t s_dev_hub[] = {
    OPEN_PANEL,
    TAP(UI(SETTINGS_BENCH_DEV)),
    SCROLL,
    SWIPE_AWAY,
    CLOSE_PANEL,
};

// Open a developer page from the hub, scroll it, watch it refresh, and go back out the way in.
#define DEV_PAGE_VISIT(button)                                                                       \
    OPEN_PANEL, TAP(UI(SETTINGS_BENCH_DEV)), TAP(UI(button)), SCROLL, WAIT(LIVE_FRAMES), SWIPE_AWAY, \
        SWIPE_AWAY, CLOSE_PANEL

static const step_t s_dev_link[] = {DEV_PAGE_VISIT(SETTINGS_BENCH_HUB_LINK)};
static const step_t s_dev_input[] = {DEV_PAGE_VISIT(SETTINGS_BENCH_HUB_INPUT)};
static const step_t s_dev_draw[] = {DEV_PAGE_VISIT(SETTINGS_BENCH_HUB_DRAW)};
static const step_t s_dev_system[] = {DEV_PAGE_VISIT(SETTINGS_BENCH_HUB_SYSTEM)};

// Freeze and Live, Stop and Start: each pair leaves the recording as it found it. Reset is left out
// on purpose — it would wipe the figures the developer may have run the benchmark alongside.
static const step_t s_dev_controls[] = {
    OPEN_PANEL,
    TAP(UI(SETTINGS_BENCH_DEV)),
    TAP(UI(SETTINGS_BENCH_HUB_FREEZE)),
    TAP(UI(SETTINGS_BENCH_HUB_FREEZE)),
    TAP(UI(SETTINGS_BENCH_HUB_RECORD)),
    TAP(UI(SETTINGS_BENCH_HUB_RECORD)),
    SWIPE_AWAY,
    CLOSE_PANEL,
};

#define SCENE(name, bundle, steps) {(name), (bundle), (steps), (uint8_t)(sizeof(steps) / sizeof((steps)[0]))}

// The suite is frozen (docs/pod/06-execution-budget.md §6.6): scenarios change only on the user's
// explicit request, appended rather than inserted, so results stay comparable.
static const scenario_t s_scenarios[] = {
    SCENE("Volume", RENDER_BENCH_NORMAL, s_volume),
    SCENE("Mute", RENDER_BENCH_NORMAL, s_mute),
    SCENE("Settings panel", RENDER_BENCH_NORMAL, s_panel),
    SCENE("Brightness", RENDER_BENCH_NORMAL, s_brightness),
    SCENE("Language", RENDER_BENCH_NORMAL, s_language),
    SCENE("Info", RENDER_BENCH_NORMAL, s_info),
    SCENE("Rotate", RENDER_BENCH_NORMAL, s_rotate),
    SCENE("Dev Tools", RENDER_BENCH_DEV, s_dev_hub),
    SCENE("LINK page", RENDER_BENCH_DEV, s_dev_link),
    SCENE("INPUT page", RENDER_BENCH_DEV, s_dev_input),
    SCENE("DRAW page", RENDER_BENCH_DEV, s_dev_draw),
    SCENE("SYSTEM page", RENDER_BENCH_DEV, s_dev_system),
    SCENE("Dev controls", RENDER_BENCH_DEV, s_dev_controls),
};
#define SCENARIO_COUNT (sizeof(s_scenarios) / sizeof(s_scenarios[0]))

// ---------------------------------------------------------------------------------------------
// Figures
// ---------------------------------------------------------------------------------------------

// Frame times in 0.25 ms bins up to 100 ms, the last bin collecting everything slower: one for the
// scenario running, one per bundle. 800 B each.
#define HIST_BIN_US 250u
#define HIST_BINS 400u

typedef struct
{
    uint16_t bins[HIST_BINS];
    uint32_t frames;
    uint64_t sum_us;
    uint64_t sum_bus;
    uint64_t sum_rotate;
    uint64_t sum_px;
    uint32_t min_us;
    uint32_t max_us;
    uint32_t frames_60;
    uint32_t frames_30;
    int32_t sum_temp_dc;
    int16_t peak_temp_dc;
} tally_t;

#define FRAME_60FPS_US 16667u
#define FRAME_30FPS_US 33333u

static tally_t s_scene_tally;
static tally_t s_bundle_tally[RENDER_BENCH_BUNDLES];

static render_bench_scene_t s_scenes[SCENARIO_COUNT];
static uint8_t s_scene_count;
static render_bench_bundle_t s_bundles[RENDER_BENCH_BUNDLES];

static void tally_reset(tally_t *t)
{
    *t = (tally_t){.min_us = UINT32_MAX};
}

static void tally_add(tally_t *t, const lv_port_frame_cost_t *c, int16_t temp_dc)
{
    uint32_t bin = c->total_us / HIST_BIN_US;
    bin = bin >= HIST_BINS ? HIST_BINS - 1u : bin;
    if (t->bins[bin] < UINT16_MAX)
    {
        t->bins[bin]++;
    }
    t->frames++;
    t->sum_us += c->total_us;
    t->sum_bus += c->bus_us;
    t->sum_rotate += c->rotate_us;
    t->sum_px += c->px;
    t->min_us = c->total_us < t->min_us ? c->total_us : t->min_us;
    t->max_us = c->total_us > t->max_us ? c->total_us : t->max_us;
    if (c->total_us <= FRAME_60FPS_US)
    {
        t->frames_60++;
    }
    else if (c->total_us <= FRAME_30FPS_US)
    {
        t->frames_30++;
    }
    t->sum_temp_dc += temp_dc;
    if (t->frames == 1u || temp_dc > t->peak_temp_dc)
    {
        t->peak_temp_dc = temp_dc;
    }
}

// Nearest rank, read as the upper edge of the bin it falls in; the worst frame bounds it, so the
// last bin and a percentile that lands on the worst frame read exactly.
static uint32_t tally_percentile(const tally_t *t, uint32_t pct)
{
    if (t->frames == 0u)
    {
        return 0;
    }
    const uint32_t rank = (t->frames * pct + 99u) / 100u;
    uint32_t seen = 0;
    for (uint32_t i = 0; i < HIST_BINS; i++)
    {
        seen += t->bins[i];
        if (seen >= rank)
        {
            const uint32_t edge = (i + 1u) * HIST_BIN_US;
            return edge < t->max_us ? edge : t->max_us;
        }
    }
    return t->max_us;
}

static void finish_scene(const scenario_t *sc, bool completed)
{
    const tally_t *t = &s_scene_tally;
    render_bench_scene_t *r = &s_scenes[s_scene_count++];
    *r = (render_bench_scene_t){
        .name = sc->name,
        .bundle = sc->bundle,
        .completed = completed,
        .frames = (uint16_t)(t->frames > UINT16_MAX ? UINT16_MAX : t->frames),
    };
    if (t->frames > 0u)
    {
        r->avg_us = (uint32_t)(t->sum_us / t->frames);
        r->p95_us = tally_percentile(t, 95);
        r->max_us = t->max_us;
        r->px = (uint32_t)(t->sum_px / t->frames);
    }

    render_bench_bundle_t *b = &s_bundles[sc->bundle];
    b->scenes++;
    b->completed = (uint8_t)(b->completed + (completed ? 1u : 0u));
}

static void finish_bundles(void)
{
    for (uint8_t i = 0; i < RENDER_BENCH_BUNDLES; i++)
    {
        const tally_t *t = &s_bundle_tally[i];
        render_bench_bundle_t *b = &s_bundles[i];
        b->frames = t->frames;
        b->total_us = t->sum_us;
        if (t->frames == 0u)
        {
            continue;
        }
        b->min_us = t->min_us;
        b->avg_us = (uint32_t)(t->sum_us / t->frames);
        b->p95_us = tally_percentile(t, 95);
        b->p99_us = tally_percentile(t, 99);
        b->max_us = t->max_us;
        b->bus_us = (uint32_t)(t->sum_bus / t->frames);
        b->rotate_us = (uint32_t)(t->sum_rotate / t->frames);
        // Rotation runs on Core 0 alongside the drawing (display/panel_delivery.h), so only this
        // core's wait for the delivery comes off the frame; rotate is reported beside it.
        b->draw_us = b->avg_us > b->bus_us ? b->avg_us - b->bus_us : 0u;
        b->px = (uint32_t)(t->sum_px / t->frames);
        b->frames_60fps = t->frames_60;
        b->frames_30fps = t->frames_30;
        b->temp_avg_dc = (int16_t)(t->sum_temp_dc / (int32_t)t->frames);
        b->temp_peak_dc = t->peak_temp_dc;
    }
}

// ---------------------------------------------------------------------------------------------
// The player
// ---------------------------------------------------------------------------------------------

#define SETTLE_MAX 150u    // 2.4 s of the benchmark's clock: nothing in a scenario takes longer
#define SETTLE_QUIET 2u    // frames in a row that draw nothing, with no animation running
#define SCROLL_STROKES 8u  // the most strokes a scroll takes each way
#define STROKE_PX 300      // a stroke's travel: most of the screen's height, clear of the rim
#define STROKE_DRAG_FRAMES 15u
#define STROKE_STOP_FRAMES 10u // longer than the slides' 150 ms speed window: no fling
#define STROKE_FLICK_FRAMES 5u

typedef enum
{
    PHASE_IDLE = 0,
    PHASE_SETUP,
    PHASE_FRAMES,
    PHASE_TEARDOWN,
    PHASE_CATCH_UP, // the last frame's step of the benchmark's clock still ahead: wait it out (lv_port.h)
} phase_t;

static phase_t s_phase;
static uint8_t s_scenario;
static pod_settings_values_t s_saved; // the user's, put back at the end

static bool s_service_at_start;
static bool s_service_at_end;

// The finger and where the script is.
static uint8_t s_pc;
static uint16_t s_sub;
static bool s_failed;
static bool s_down;
static lv_point_t s_finger;
static int16_t s_arc_pct; // where on the arc the finger is, -1 when it is not on it
static lv_point_t s_move_from;
static at_t s_move_to;
static int16_t s_move_from_pct;
static uint8_t s_quiet;
static uint32_t s_last_px;

// A scroll in progress (OP_SCROLL): strokes out to the other end, then flicks back home.
typedef struct
{
    lv_point_t from;
    lv_coord_t dy;
    uint8_t drag;
    uint8_t stop;
    uint16_t f;
} stroke_t;

static struct
{
    bool back;
    uint8_t strokes;
    lv_coord_t home;
    lv_coord_t target;
    stroke_t stroke;
} s_scroll;

static bool service_connected(void)
{
    pod_render_state_event_t s;
    pod_state_mailbox_read(&s);
    return (pod_link_state_t)s.link_state == POD_LINK_ACTIVE;
}

// A frame rendered and thrown away: absorbs whatever a setup or teardown invalidated, so the first
// measured frame of a scenario carries only its own work.
static void settle_discard(void)
{
    lv_port_frame_cost_t discard;
    lv_port_bench_frame(&discard);
}

// One step of the clock: the finger's sample, LVGL's input and timers, then the frame, measured.
// Frames that draw nothing (the finger holding still, a page with nothing new) are not counted:
// they cost nothing a user would see.
static void frame(void)
{
    lv_port_bench_touch(s_down, s_finger.x, s_finger.y);
    lv_port_bench_advance();
    lv_port_frame_cost_t c;
    lv_port_bench_frame(&c);
    s_last_px = c.px;
    if (c.px == 0u)
    {
        return;
    }
    // A fresh reading per frame, taken after the frame has been timed so it never counts against
    // it. 8 conversions (~16 µs) keep a single reading's noise to a few tenths.
    const int16_t temp = temp_monitor_read_dc(8);
    tally_add(&s_scene_tally, &c, temp);
    tally_add(&s_bundle_tally[s_scenarios[s_scenario].bundle], &c, temp);
}

static bool resolve(const at_t *at, lv_point_t *out)
{
    switch ((at_kind_t)at->kind)
    {
    case AT_XY:
        out->x = at->a;
        out->y = at->b;
        return true;
    case AT_ARC:
        main_screen_bench_arc_point((uint8_t)at->a, out);
        return true;
    case AT_UI:
        return settings_panel_bench_point((settings_bench_target_t)at->target, (uint8_t)at->a, out);
    }
    return false;
}

// One frame of a stroke; true once it has ended and everything it set moving has settled.
static bool stroke_frame(stroke_t *k)
{
    const uint16_t release = (uint16_t)(k->drag + k->stop + 1u);
    if (k->f == 0u)
    {
        s_finger = k->from;
        s_down = true;
    }
    else if (k->f <= k->drag)
    {
        s_finger.x = k->from.x;
        s_finger.y = (lv_coord_t)(k->from.y + (int32_t)k->dy * k->f / k->drag);
    }
    else if (k->f == release)
    {
        s_down = false;
        s_quiet = 0;
    }
    frame();
    if (k->f < release)
    {
        k->f++;
        return false;
    }
    s_quiet = (s_last_px == 0u && lv_anim_count_running() == 0u) ? (uint8_t)(s_quiet + 1u) : 0u;
    if (s_quiet >= SETTLE_QUIET || ++k->f >= release + SETTLE_MAX)
    {
        return true;
    }
    return false;
}

// A stroke toward `target` from `offset`: the content follows the finger up, so a finger moving up
// scrolls toward the end. A flick lifts while still moving, and the page coasts.
static void stroke_begin(lv_coord_t offset, lv_coord_t target, bool flick)
{
    const bool up = target > offset;
    s_scroll.stroke = (stroke_t){
        .from = {233, (lv_coord_t)(up ? 233 + STROKE_PX / 2 : 233 - STROKE_PX / 2)},
        .dy = (lv_coord_t)(up ? -STROKE_PX : STROKE_PX),
        .drag = (uint8_t)(flick ? STROKE_FLICK_FRAMES : STROKE_DRAG_FRAMES),
        .stop = (uint8_t)(flick ? 0u : STROKE_STOP_FRAMES),
    };
}

// OP_SCROLL. False when the step is over without having produced a frame (the page does not scroll).
static bool scroll_frame(void)
{
    lv_coord_t offset;
    lv_coord_t max;
    if (s_sub == 0u)
    {
        if (!settings_panel_bench_page_scroll(&offset, &max))
        {
            return false;
        }
        s_scroll.back = false;
        s_scroll.strokes = 0;
        s_scroll.home = offset;
        s_scroll.target = offset < max / 2 ? max : 0;
        stroke_begin(offset, s_scroll.target, false);
    }
    s_sub++;
    if (!stroke_frame(&s_scroll.stroke))
    {
        return true;
    }

    if (!settings_panel_bench_page_scroll(&offset, &max))
    {
        s_sub = 0;
        s_pc++;
        return true;
    }
    const lv_coord_t goal = s_scroll.back ? s_scroll.home : s_scroll.target;
    if (offset != goal && ++s_scroll.strokes < SCROLL_STROKES)
    {
        stroke_begin(offset, goal, s_scroll.back);
        return true;
    }
    if (!s_scroll.back)
    {
        s_scroll.back = true;
        s_scroll.strokes = 0;
        stroke_begin(offset, s_scroll.home, true);
        return true;
    }
    s_sub = 0;
    s_pc++;
    return true;
}

// Plays the script up to its next frame. False when the scenario is over: its end reached, or a
// target not on screen where the script expected it.
static bool play(void)
{
    const scenario_t *sc = &s_scenarios[s_scenario];
    while (s_pc < sc->step_count)
    {
        const step_t *st = &sc->steps[s_pc];
        switch ((op_t)st->op)
        {
        case OP_PRESS:
            if (!resolve(&st->at, &s_finger))
            {
                s_failed = true;
                return false;
            }
            s_arc_pct = st->at.kind == AT_ARC ? st->at.a : -1;
            s_down = true;
            frame();
            s_pc++;
            return true;

        case OP_MOVE:
        {
            if (s_sub == 0u)
            {
                s_move_from = s_finger;
                s_move_from_pct = s_arc_pct;
                s_move_to = st->at;
            }
            s_sub++;
            const int32_t n = st->frames;
            const int32_t i = s_sub;
            if (s_move_to.kind == AT_ARC && s_move_from_pct >= 0)
            {
                // Round the arc, not across it: the knob follows the finger's angle.
                s_arc_pct = (int16_t)(s_move_from_pct + (s_move_to.a - s_move_from_pct) * i / n);
                main_screen_bench_arc_point((uint8_t)s_arc_pct, &s_finger);
            }
            else
            {
                lv_point_t to;
                if (!resolve(&s_move_to, &to))
                {
                    s_failed = true;
                    return false;
                }
                s_arc_pct = -1;
                s_finger.x = (lv_coord_t)(s_move_from.x + (to.x - s_move_from.x) * i / n);
                s_finger.y = (lv_coord_t)(s_move_from.y + (to.y - s_move_from.y) * i / n);
            }
            frame();
            if (s_sub >= st->frames)
            {
                s_sub = 0;
                s_pc++;
            }
            return true;
        }

        case OP_HOLD:
        case OP_WAIT:
            if (st->op == OP_WAIT)
            {
                s_down = false;
            }
            frame();
            if (++s_sub >= st->frames)
            {
                s_sub = 0;
                s_pc++;
            }
            return true;

        case OP_RELEASE:
            s_down = false;
            frame();
            s_pc++;
            return true;

        case OP_SETTLE:
            if (s_sub == 0u)
            {
                s_quiet = 0;
            }
            frame();
            s_quiet = (s_last_px == 0u && lv_anim_count_running() == 0u) ? (uint8_t)(s_quiet + 1u) : 0u;
            if (s_quiet >= SETTLE_QUIET || ++s_sub >= SETTLE_MAX)
            {
                s_sub = 0;
                s_pc++;
            }
            return true;

        case OP_SCROLL:
            if (scroll_frame())
            {
                return true;
            }
            s_sub = 0;
            s_pc++;
            break; // nothing to scroll: on to the next step in this same call
        }
    }
    return false;
}

// The same starting point for every scenario, whatever the one before left behind.
static void apply_bench_settings(void)
{
    pod_settings_set_brightness(BENCH_BRIGHTNESS);
    pod_settings_set_dim_brightness(BENCH_DIM);
    pod_settings_set_idle_dim_timeout_s(BENCH_TIMEOUT_S);
    lv_port_set_orientation(pod_settings_set_orientation(0));
    const uint8_t lang = i18n_language_at(0)->id;
    if (i18n_language() != lang)
    {
        pod_settings_set_language_id(lang);
        i18n_set_language(lang);
        main_screen_refresh_texts();
    }
}

static void restore_user_settings(void)
{
    pod_settings_set_brightness(s_saved.brightness);
    pod_settings_set_dim_brightness(s_saved.dim_brightness);
    pod_settings_set_idle_dim_timeout_s(s_saved.idle_dim_timeout_s);
    lv_port_set_orientation(pod_settings_set_orientation(s_saved.orientation));
    if (i18n_language() != s_saved.language_id)
    {
        pod_settings_set_language_id(s_saved.language_id);
        i18n_set_language(s_saved.language_id);
        main_screen_refresh_texts();
    }
}

static void scenario_reset(void)
{
    s_down = false;
    lv_port_bench_touch(false, s_finger.x, s_finger.y);
    settings_panel_bench_reset();
    main_screen_bench_hold(true);
    apply_bench_settings();
}

void render_bench_start(void)
{
    if (s_phase != PHASE_IDLE)
    {
        return;
    }
    s_scene_count = 0;
    for (uint8_t i = 0; i < RENDER_BENCH_BUNDLES; i++)
    {
        s_bundles[i] = (render_bench_bundle_t){0};
        tally_reset(&s_bundle_tally[i]);
    }
    s_scenario = 0;
    s_phase = PHASE_SETUP;
    s_service_at_start = service_connected();
    s_saved = *pod_settings();

    // The script is the only finger from here: the panel's own samples are dropped (lv_port.c).
    lv_port_bench_begin();
}

bool render_bench_running(void)
{
    return s_phase != PHASE_IDLE;
}

void render_bench_step(void)
{
    switch (s_phase)
    {
    case PHASE_IDLE:
        return;

    case PHASE_SETUP:
        tally_reset(&s_scene_tally);
        s_pc = 0;
        s_sub = 0;
        s_failed = false;
        s_arc_pct = -1;
        scenario_reset();
        settle_discard();
        s_phase = PHASE_FRAMES;
        return;

    case PHASE_FRAMES:
        // Never ahead of real time: a frame is due once the real clock has reached the benchmark's,
        // so the run is paced like the panel's 60 Hz at most, and LVGL's clock is never ahead of the
        // real one when the run hands it back.
        if (!lv_port_bench_clock_caught_up())
        {
            return;
        }
        if (!play())
        {
            s_phase = PHASE_TEARDOWN;
        }
        return;

    case PHASE_TEARDOWN:
    {
        const bool completed = !s_failed && settings_panel_bench_closed();
        // Lift the finger first, so nothing it was holding is left pressed under the reset.
        s_down = false;
        lv_port_bench_touch(false, s_finger.x, s_finger.y);
        lv_port_bench_advance();
        scenario_reset();
        settle_discard();
        finish_scene(&s_scenarios[s_scenario], completed);
        if (++s_scenario < SCENARIO_COUNT)
        {
            s_phase = PHASE_SETUP;
            return;
        }
        finish_bundles();
        s_phase = PHASE_CATCH_UP;
        return;
    }

    case PHASE_CATCH_UP:
        if (!lv_port_bench_clock_caught_up())
        {
            return;
        }
        break;
    }

    // Done: give the screen back, then show what was measured.
    s_phase = PHASE_IDLE;
    s_service_at_end = service_connected();
    lv_port_bench_end();
    restore_user_settings();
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

uint8_t render_bench_scene_count(void)
{
    return s_scene_count;
}

const render_bench_scene_t *render_bench_scene(uint8_t index)
{
    return index < s_scene_count ? &s_scenes[index] : NULL;
}

const render_bench_bundle_t *render_bench_bundle(render_bench_bundle_id_t bundle)
{
    return bundle < RENDER_BENCH_BUNDLES ? &s_bundles[bundle] : NULL;
}

#endif
