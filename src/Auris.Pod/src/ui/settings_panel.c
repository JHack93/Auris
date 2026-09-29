#include "ui/settings_panel.h"

#include <string.h>

#include "pico/unique_id.h"
#ifdef POD_DEV_TOOLS
#include "hardware/clocks.h" // the benchmark summary reports the system clock
#endif

#include "auris_protocol.h" // AURIS_PROTOCOL_VERSION, AURIS_AUDIO_ALIAS_LENGTH
#include "display/co5300.h"
#include "pod_settings.h"
#include "pod_version.h"
#include "ui/auris_icons.h"
#include "ui/i18n.h"
#include "ui/input_tunables.h"
#include "ui/lv_port.h"
#include "ui/main_screen.h"
#include "ui/palette.h"
#include "chip_info.h"
#include "temp_monitor.h"
#include "touch/ft6146.h" // the Touch page (TEMPORARY, first-tap-lost investigation)
#include "ui/render_bench.h"
#include "ui/text_wrap.h"

// ---------------------------------------------------------------------------------------------
// Geometry
//
// The panel and every page are full-size discs, the same circle as the panel glass, so what slides
// in reads as a second surface rather than as a rectangle crossing a round screen.
// ---------------------------------------------------------------------------------------------

#define DISC_D CO5300_WIDTH

// The buttons. 104 px is ~8 mm at 326 ppi, a comfortable finger target. At most three to a row with
// a 24 px gap, 360 px — see panel_layout for how rows are formed and how far each may go from centre.
#define BUTTON_D 104
#define BUTTON_GAP 24
#define BUTTON_PITCH (BUTTON_D + BUTTON_GAP)
#define MAX_COLUMNS 3

// How close a button may come to the panel's round edge. 30 px matches the rim gap of a bottom row
// of three resting above a one-line status, so a list scrolled to its top ends as far from the edge
// as it does at its bottom (user, 2026-09-28).
#define RIM_MARGIN 30

// The scrollbar: an arc along the right-hand rim, 30° either side of 3 o'clock, drawn only when the
// list scrolls. Its thumb is as long as the share of the list on screen, never shorter than
// SCROLLBAR_MIN_THUMB. Close to the rim and short enough to keep ~11 px clear of the right-hand
// buttons wherever the scroll leaves them (found touching on hardware at 8 px / 35°, 2026-09-28).
#define SCROLLBAR_INSET 3
#define SCROLLBAR_W 6
#define SCROLLBAR_HALF_SPAN 30
#define SCROLLBAR_MIN_THUMB 12

// The status at the bottom sits where the main screen's name label does, so the eye finds it in
// the same place; see main_screen.c's NAME_Y and NAME_W for how those were derived.
#define STATUS_Y 172
#define STATUS_W 264

// Page content is laid out inside this width. At the vertical extent a page uses (about ±130 px),
// the chord is ~386 px, so 280 leaves a margin either side.
#define PAGE_W 280
#define SLIDER_W 240

// ---------------------------------------------------------------------------------------------
// The slide: one disc following the finger along one axis, then finishing or undoing the move.
//
// `pos` is the offset along the axis, 0 when fully shown and `hidden` when fully off screen.
//
// The disc is always solid, and the main screen is not drawn at all while the panel is anywhere on
// screen — so it slides in over black. Chosen by the user on hardware, 2026-09-25, from measured
// alternatives: a slide repaints nearly the whole screen every frame, and LVGL never skips drawing
// the screen under a top-layer object, however opaque, so the full-circle volume arc was being
// rasterised in every band of every frame. A fade over live content needs exactly that, and ran
// at 70-200 ms a frame; dropping the fade and the content beneath it is what makes the slide cheap.
// ---------------------------------------------------------------------------------------------

// Touch is sampled only between frames, and a frame of a full-screen slide can take tens of
// milliseconds, so samples arrive far apart exactly when the finger is fastest. The first version
// used an 80 ms window and discarded a release that came late after the last sample; on hardware
// that read nearly every flick as zero speed, leaving only the distance threshold (2026-09-25).
// So: a wider window, and always at least the two newest samples, however far apart.
#define VELOCITY_SAMPLES 8
#define VELOCITY_WINDOW_MS 150

// Where something was when: the samples a release speed is computed from. Shared by the slides and
// the momentum scrolling below.
typedef struct
{
    lv_coord_t pos[VELOCITY_SAMPLES];
    uint32_t t[VELOCITY_SAMPLES];
    uint8_t samples;
    uint8_t next;
} velocity_t;

static void velocity_reset(velocity_t *v)
{
    v->samples = 0;
    v->next = 0;
}

static void velocity_sample(velocity_t *v, lv_coord_t pos, uint32_t t)
{
    v->pos[v->next] = pos;
    v->t[v->next] = t;
    v->next = (uint8_t)((v->next + 1u) % VELOCITY_SAMPLES);
    if (v->samples < VELOCITY_SAMPLES)
    {
        v->samples++;
    }
}

// Pixels per second, positive when the position was growing.
static int32_t velocity_px_s(const velocity_t *v)
{
    if (v->samples < 2)
    {
        return 0;
    }
    const uint8_t newest = (uint8_t)((v->next + VELOCITY_SAMPLES - 1u) % VELOCITY_SAMPLES);
    const uint32_t now = v->t[newest];

    // The oldest sample still inside the window, but never fewer than two. A finger held still
    // before lifting needs no special case: LVGL keeps reporting it while pressed, so the window
    // fills with samples at one position and the speed comes out as zero on its own.
    uint8_t oldest = (uint8_t)((newest + VELOCITY_SAMPLES - 1u) % VELOCITY_SAMPLES);
    for (uint8_t i = 2; i < v->samples; i++)
    {
        const uint8_t k = (uint8_t)((newest + VELOCITY_SAMPLES - i) % VELOCITY_SAMPLES);
        if (now - v->t[k] > VELOCITY_WINDOW_MS)
        {
            break;
        }
        oldest = k;
    }

    const uint32_t dt = now - v->t[oldest];
    if (dt == 0u)
    {
        return 0;
    }
    return ((int32_t)v->pos[newest] - (int32_t)v->pos[oldest]) * 1000 / (int32_t)dt;
}

typedef struct slide slide_t;

struct slide
{
    lv_obj_t *obj;
    bool horizontal;
    lv_coord_t pos;
    lv_coord_t hidden;
    // Whether the disc was fully shown when the gesture began: that is what "past the threshold"
    // is measured from.
    bool from_shown;
    void (*settled)(bool shown);
    velocity_t vel;
};

static lv_coord_t abs_coord(lv_coord_t v)
{
    return v < 0 ? (lv_coord_t)-v : v;
}

static void slide_apply(slide_t *s, lv_coord_t pos)
{
    s->pos = pos;
    if (s->horizontal)
    {
        lv_obj_set_x(s->obj, pos);
    }
    else
    {
        lv_obj_set_y(s->obj, pos);
    }

    if (!s->horizontal)
    {
        main_screen_set_covered(pos != s->hidden);
    }
}

static void slide_anim_exec(void *var, int32_t value)
{
    slide_apply((slide_t *)var, (lv_coord_t)value);
}

static void slide_samples_reset(slide_t *s)
{
    velocity_reset(&s->vel);
}

// Records a position without moving the disc and without clamping it to the travel — for where the
// finger was when the press BEGAN. A quick flick can start and end between two slow frames of a
// full-screen slide, so it may deliver no more than one sample of its own; this one is what still
// gives it a speed (hardware, 2026-09-25: faster gestures failed ~90% of the time without it).
static void slide_sample_raw(slide_t *s, lv_coord_t pos, uint32_t t)
{
    velocity_sample(&s->vel, pos, t);
}

// When the press being handled went down. Not LVGL's pr_timestamp: that is when LVGL processed
// the press, which after a slow frame can be long after the finger actually landed.
static uint32_t press_time(void)
{
    return lv_port_input_time();
}

// Moves the disc to `pos`, clamped to its travel, and remembers where it was when.
static void slide_track(slide_t *s, lv_coord_t pos)
{
    const lv_coord_t lo = s->hidden < 0 ? s->hidden : 0;
    const lv_coord_t hi = s->hidden < 0 ? 0 : s->hidden;
    pos = pos < lo ? lo : (pos > hi ? hi : pos);

    // When the finger was THERE, not when LVGL got round to processing it — samples taken during a
    // slow frame arrive in a burst (lv_port_input_time).
    slide_sample_raw(s, pos, lv_port_input_time());
    slide_apply(s, pos);
}

// Pixels per second TOWARD being shown — positive means the finger was bringing the disc in.
static int32_t slide_velocity_in(const slide_t *s)
{
    const int32_t v = velocity_px_s(&s->vel);
    // Toward shown is toward 0, i.e. against the sign of `hidden`.
    return s->hidden < 0 ? v : -v;
}

static void slide_ready(lv_anim_t *a)
{
    slide_t *s = (slide_t *)a->var;
    if (s->settled != NULL)
    {
        s->settled(s->pos == 0);
    }
}

static void slide_to(slide_t *s, bool show)
{
    lv_anim_del(s, slide_anim_exec);

    const lv_coord_t target = show ? 0 : s->hidden;
    const uint32_t distance = (uint32_t)abs_coord((lv_coord_t)(target - s->pos));
    if (distance == 0u)
    {
        slide_apply(s, target);
        if (s->settled != NULL)
        {
            s->settled(show);
        }
        return;
    }

    lv_anim_t a;
    lv_anim_init(&a);
    lv_anim_set_var(&a, s);
    lv_anim_set_exec_cb(&a, slide_anim_exec);
    lv_anim_set_values(&a, s->pos, target);
    // A constant speed rather than a constant duration: a disc released a few pixels from home
    // should get there at once, not take as long as one released at the far end.
    uint32_t ms = distance * 1000u / input_tunables()->slide_settle_px_s;
    lv_anim_set_time(&a, ms == 0u ? 1u : ms);
    lv_anim_set_path_cb(&a, lv_anim_path_ease_out);
    lv_anim_set_ready_cb(&a, slide_ready);
    lv_anim_start(&a);
}

// The release rule, the same one phones and watches use:
//
//   - a flick faster than slide_fling_px_s decides by its direction alone;
//   - otherwise any clear movement decides by its direction — reversing before letting go means
//     "no, put it back";
//   - a finger that stopped before lifting decides by how far the disc got.
//
// "Clear movement" is an eighth of the fling speed: slower than that is a contact patch drifting,
// not a direction anyone chose.
static void slide_release(slide_t *s)
{
    const int32_t fling = input_tunables()->slide_fling_px_s;
    const int32_t v = slide_velocity_in(s);

    bool show;
    if (v > fling / 8)
    {
        show = true;
    }
    else if (v < -fling / 8)
    {
        show = false;
    }
    else
    {
        const int32_t span = abs_coord(s->hidden);
        const int32_t shown_pct = (span - abs_coord(s->pos)) * 100 / span;
        const int32_t commit = input_tunables()->slide_commit_pct;
        show = s->from_shown ? (shown_pct > 100 - commit) : (shown_pct >= commit);
    }
    slide_to(s, show);
}

// ---------------------------------------------------------------------------------------------
// The scrollbar: an arc along a disc's right-hand rim (SCROLLBAR_*), on the disc itself so it stays
// put while the content moves. Display only: not clickable, so every touch still reaches the disc.
// ---------------------------------------------------------------------------------------------

// A disc clips its children to its square box, not its circle: content that scrolls past the edge
// is hidden only by the round glass, which stops working the moment the disc slides — the corners
// between circle and square come into view (hardware, 2026-09-28). This ring in the screen's
// background colour (AURIS_COLOR_BACKGROUND, so it follows a theme), laid over the
// content and moving with the disc, covers them: from the disc's edge out to past the square's
// corners (√2 × 233 − 233 ≈ 97 px). Only on discs whose content scrolls; the rest never overflow.
// Cheaper than LVGL's clip_corner, which masks every child's drawing with the circle.
#define RING_MASK_W 100

static lv_obj_t *bare_obj(lv_obj_t *parent); // with the shared pieces, below

static lv_obj_t *ring_mask_create(lv_obj_t *disc)
{
    lv_obj_t *m = bare_obj(disc);
    lv_obj_set_size(m, DISC_D + 2 * RING_MASK_W, DISC_D + 2 * RING_MASK_W);
    lv_obj_center(m);
    lv_obj_set_style_radius(m, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_border_width(m, RING_MASK_W, LV_PART_MAIN);
    lv_obj_set_style_border_color(m, AURIS_COLOR_BACKGROUND, LV_PART_MAIN);
    lv_obj_set_style_border_opa(m, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_clear_flag(m, LV_OBJ_FLAG_CLICKABLE);
    return m;
}

static lv_obj_t *scrollbar_create(lv_obj_t *disc)
{
    lv_obj_t *bar = lv_arc_create(disc);
    lv_obj_remove_style_all(bar);
    lv_obj_clear_flag(bar, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_set_size(bar, DISC_D - 2 * SCROLLBAR_INSET, DISC_D - 2 * SCROLLBAR_INSET);
    lv_obj_center(bar);
    lv_arc_set_bg_angles(bar, 360 - SCROLLBAR_HALF_SPAN, SCROLLBAR_HALF_SPAN);
    lv_obj_set_style_arc_width(bar, SCROLLBAR_W, LV_PART_MAIN);
    lv_obj_set_style_arc_color(bar, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_arc_rounded(bar, true, LV_PART_MAIN);
    lv_obj_set_style_arc_width(bar, SCROLLBAR_W, LV_PART_INDICATOR);
    lv_obj_set_style_arc_color(bar, AURIS_COLOR_ON_SURFACE, LV_PART_INDICATOR);
    lv_obj_set_style_arc_rounded(bar, true, LV_PART_INDICATOR);
    lv_obj_add_flag(bar, LV_OBJ_FLAG_HIDDEN);
    return bar;
}

// `from_top` is how far the content has scrolled away from its top, 0..max; `content_h` its full
// height. Hidden when there is nothing to scroll.
static void scrollbar_update(lv_obj_t *bar, lv_coord_t from_top, lv_coord_t max, lv_coord_t content_h)
{
    if (max <= 0 || content_h <= 0)
    {
        lv_obj_add_flag(bar, LV_OBJ_FLAG_HIDDEN);
        return;
    }
    lv_obj_clear_flag(bar, LV_OBJ_FLAG_HIDDEN);

    // LVGL's angles run clockwise from 3 o'clock, so the track's top end is at -HALF_SPAN. The
    // thumb is as long as the share of the content on screen, never shorter than MIN_THUMB.
    const int32_t span = 2 * SCROLLBAR_HALF_SPAN;
    const int32_t shown = content_h > max ? content_h - max : 0;
    int32_t thumb = span * shown / content_h;
    thumb = thumb < SCROLLBAR_MIN_THUMB ? SCROLLBAR_MIN_THUMB : thumb;
    const int32_t start = -SCROLLBAR_HALF_SPAN + (span - thumb) * from_top / max;
    lv_arc_set_angles(bar, (uint16_t)((start + 360) % 360), (uint16_t)((start + thumb + 360) % 360));
}

// ---------------------------------------------------------------------------------------------
// Momentum scrolling: a list released while moving fast enough carries on, slowing at a constant
// rate until it stops or reaches an end (user, 2026-09-28). Used by the panel's button list and by
// tall pages; each owns its offset and range, and hands over a function that shows a new offset.
// ---------------------------------------------------------------------------------------------

typedef struct
{
    lv_coord_t *value;
    const lv_coord_t *max;
    void (*apply)(void);
    velocity_t vel;
    lv_coord_t start;
    int32_t v; // px/s at release, positive toward max
} kinetic_t;

// `t` is milliseconds since release. Constant deceleration: d = v t - a t² / 2, with the anim's
// duration set to the moment the speed reaches zero.
static void kinetic_exec(void *var, int32_t t)
{
    kinetic_t *k = (kinetic_t *)var;
    const int64_t a = input_tunables()->scroll_decel_px_s2;
    const int64_t d = (int64_t)k->v * t / 1000 - (k->v < 0 ? -1 : 1) * a * t * t / 2000000;
    int32_t p = (int32_t)(k->start + d);
    p = p < 0 ? 0 : (p > *k->max ? *k->max : p);
    if (p != *k->value)
    {
        *k->value = (lv_coord_t)p;
        k->apply();
    }
}

static void kinetic_stop(kinetic_t *k)
{
    lv_anim_del(k, kinetic_exec);
}

// A press stops a coasting list where it is, and starts measuring afresh.
static void kinetic_press(kinetic_t *k)
{
    kinetic_stop(k);
    velocity_reset(&k->vel);
    velocity_sample(&k->vel, *k->value, press_time());
}

// After each scroll step, so the speed is the list's, not the finger's.
static void kinetic_track(kinetic_t *k)
{
    velocity_sample(&k->vel, *k->value, lv_port_input_time());
}

static void kinetic_release(kinetic_t *k)
{
    kinetic_track(k);
    const int32_t v = velocity_px_s(&k->vel);
    const int32_t speed = v < 0 ? -v : v;
    if (speed < (int32_t)input_tunables()->scroll_fling_min_px_s)
    {
        return;
    }
    // Already at the end it is heading for: nothing to coast into.
    if ((v > 0 && *k->value >= *k->max) || (v < 0 && *k->value <= 0))
    {
        return;
    }
    k->start = *k->value;
    k->v = v;

    lv_anim_t a;
    lv_anim_init(&a);
    lv_anim_set_var(&a, k);
    lv_anim_set_exec_cb(&a, kinetic_exec);
    const uint32_t ms = (uint32_t)speed * 1000u / input_tunables()->scroll_decel_px_s2;
    lv_anim_set_values(&a, 0, (int32_t)ms);
    lv_anim_set_time(&a, ms == 0u ? 1u : ms);
    lv_anim_set_path_cb(&a, lv_anim_path_linear);
    lv_anim_start(&a);
}

// ---------------------------------------------------------------------------------------------
// Shared pieces
// ---------------------------------------------------------------------------------------------

// Every object here starts from no style at all, so the default theme's paddings, borders and
// scrollbars never leak into a surface drawn for a round panel.
static lv_obj_t *bare_obj(lv_obj_t *parent)
{
    lv_obj_t *o = lv_obj_create(parent);
    lv_obj_remove_style_all(o);
    lv_obj_clear_flag(o, LV_OBJ_FLAG_SCROLLABLE);
    return o;
}

static lv_obj_t *disc_create(void)
{
    lv_obj_t *d = bare_obj(lv_layer_top());
    lv_obj_set_size(d, DISC_D, DISC_D);
    lv_obj_set_pos(d, 0, 0);
    lv_obj_set_style_radius(d, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(d, AURIS_COLOR_PANEL, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(d, LV_OPA_COVER, LV_PART_MAIN);
    // Takes every touch that lands on it, so nothing underneath reacts while it is up.
    lv_obj_add_flag(d, LV_OBJ_FLAG_CLICKABLE);
    // Never hands a drag to a scrollable ancestor. Found on hardware: a page pushed past the screen
    // edge made the top layer scrollable, LVGL scrolled it — panel and page together — and left it
    // wherever the finger stopped.
    lv_obj_clear_flag(d, LV_OBJ_FLAG_SCROLL_CHAIN);
    return d;
}

static lv_obj_t *text_label(lv_obj_t *parent, const lv_font_t *font, lv_color_t color)
{
    lv_obj_t *l = lv_label_create(parent);
    lv_obj_set_style_text_font(l, font, LV_PART_MAIN);
    lv_obj_set_style_text_color(l, color, LV_PART_MAIN);
    lv_obj_set_style_text_align(l, LV_TEXT_ALIGN_CENTER, LV_PART_MAIN);
    return l;
}

// Distance, not LVGL's CLICKED, separates a tap from a drag here too — for the reason main_screen.c
// gives: CLICKED fires whenever the release lands on the same object, which a drag on a large
// target does.
typedef struct
{
    lv_point_t origin;
    lv_point_t last;
    bool moved;
    lv_obj_t *target;
} touch_track_t;

static void track_press(touch_track_t *t, lv_event_t *e)
{
    lv_indev_get_point(lv_event_get_indev(e), &t->origin);
    t->last = t->origin;
    t->moved = false;
    t->target = lv_event_get_target(e);
}

// Returns true once the press has travelled far enough to be a drag.
static bool track_moved(touch_track_t *t, const lv_point_t *p)
{
    if (!t->moved)
    {
        const int32_t dx = p->x - t->origin.x;
        const int32_t dy = p->y - t->origin.y;
        const int32_t limit = (int32_t)input_tunables()->move_cancel_px;
        if ((dx * dx + dy * dy) > limit * limit)
        {
            t->moved = true;
            // The button under the finger stops looking pressed the moment it stops being a tap.
            if (t->target != NULL)
            {
                lv_obj_clear_state(t->target, LV_STATE_PRESSED);
            }
        }
    }
    return t->moved;
}

// ---------------------------------------------------------------------------------------------
// Pages
// ---------------------------------------------------------------------------------------------

typedef enum
{
    PAGE_DISPLAY = 0,
    PAGE_LANGUAGE,
    PAGE_INFO,
#ifdef POD_DEV_TOOLS
    PAGE_BENCH_CONFIRM,
    PAGE_BENCH_RESULT,
    PAGE_TOUCH, // TEMPORARY: first-tap-lost investigation
#endif
} page_t;

#ifdef POD_DEV_TOOLS
static void bench_start_async(void *unused); // with the panel, below
static void touch_action(uintptr_t action);  // with the Touch page, below
#endif

static slide_t s_page_slide;
static lv_obj_t *s_page;
static page_t s_page_kind;
static touch_track_t s_page_touch;
static bool s_page_swiping;

// A page whose content is taller than the screen scrolls it vertically; a sideways drag still
// closes it. Done here rather than by LVGL for the panel's reason (apply_panel_step): one press has
// to be told apart as scroll or close, which LVGL's own scrolling cannot hand over. NULL on pages
// that fit. The offset is how far the content has moved up, 0..s_page_scroll_max.
static lv_obj_t *s_page_scroll_obj;
static lv_coord_t s_page_scroll;
static lv_coord_t s_page_scroll_max;
static lv_coord_t s_page_scroll_base_y;
static bool s_page_scrolling;

// The page's scrollbar, a child of the page disc: created only on a page that scrolls, so it goes
// whenever the page's content does.
static lv_obj_t *s_page_scrollbar;

static void page_scroll_apply(void)
{
    if (s_page_scroll_obj == NULL)
    {
        return;
    }
    lv_obj_set_y(s_page_scroll_obj, (lv_coord_t)(s_page_scroll_base_y - s_page_scroll));
    if (s_page_scrollbar != NULL)
    {
        scrollbar_update(s_page_scrollbar, s_page_scroll, s_page_scroll_max, lv_obj_get_height(s_page_scroll_obj));
    }
}

// Called by a page once it has decided it scrolls and set its offset and range.
static void page_scroll_enable(void)
{
    ring_mask_create(s_page);
    s_page_scrollbar = scrollbar_create(s_page);
    page_scroll_apply();
}

static kinetic_t s_page_kinetic = {
    .value = &s_page_scroll,
    .max = &s_page_scroll_max,
    .apply = page_scroll_apply,
};

static void page_build(page_t kind);

// While a page is open, the panel it was opened from is hidden — not merely covered (user,
// 2026-09-28). LVGL v8 skips nothing hidden behind another object on the top layer, so with the
// panel left in place every frame of a page's slide drew the panel and its buttons, then painted
// the page over them: the "page over panel" benchmark scenario, the slowest one. It is the same
// trade the panel already makes with the main screen (main_screen_set_covered): a page appears at
// once, so the panel's disappearing is never seen, and a page swiped away slides off over black;
// the panel returns when the page is gone. Defined with the panel, below.
static bool panel_hide_under_page(void); // true if it hid a visible panel
static void panel_restore_after_page(void);

// A page opened with no panel under it — the benchmark summary — would slide over the live main
// screen instead, and its ring mask (ring_mask_create) would show there as a band of background
// colour around the disc. So it covers the main screen (main_screen_set_covered) and uncovers it
// once fully gone (user, 2026-09-28).
static bool s_page_covered_main;

static void page_uncover_main(void)
{
    if (s_page_covered_main)
    {
        s_page_covered_main = false;
        main_screen_set_covered(false);
    }
}

static void page_settled(bool shown)
{
    if (shown)
    {
        return;
    }
    // Gone: nothing of it is kept, so a page costs nothing while closed and is always built in the
    // current language.
    lv_port_backlight_preview(-1);
    kinetic_stop(&s_page_kinetic);
    lv_obj_del_async(s_page);
    s_page = NULL;
    s_page_slide.obj = NULL;
    s_page_scroll_obj = NULL;
    s_page_scrollbar = NULL;
    page_uncover_main();
    panel_restore_after_page();
}

// Asynchronous because it is triggered from a tap on an object it is about to delete: rebuilding
// inside that object's own event would free it while LVGL is still dispatching to it.
static void page_rebuild_async(void *unused)
{
    (void)unused;
    if (s_page == NULL)
    {
        return;
    }
    // Keeps the disc and its position; only the content is recreated.
    kinetic_stop(&s_page_kinetic);
    lv_obj_clean(s_page);
    s_page_scroll_obj = NULL;
    s_page_scrollbar = NULL;
    page_build(s_page_kind);
}

static void language_select(uint8_t id)
{
    if (id == i18n_language())
    {
        return;
    }
    pod_settings_set_language_id(id);
    i18n_set_language(id);
    main_screen_refresh_texts();
    lv_async_call(page_rebuild_async, NULL); // the title, and which entry is marked
}

// A sideways swipe closes a page in either direction. Presses on a slider never arrive here — the
// sliders do not bubble their events — so dragging a slider only ever adjusts it.
static void page_event_cb(lv_event_t *e)
{
    const lv_event_code_t code = lv_event_get_code(e);
    lv_indev_t *indev = lv_event_get_indev(e);
    if (indev == NULL || s_page == NULL)
    {
        return;
    }
    lv_point_t p;
    lv_indev_get_point(indev, &p);

    switch (code)
    {
    case LV_EVENT_PRESSED:
        lv_anim_del(&s_page_slide, slide_anim_exec);
        track_press(&s_page_touch, e);
        s_page_swiping = false;
        s_page_scrolling = false;
        kinetic_press(&s_page_kinetic);
        s_page_slide.from_shown = (s_page_slide.pos == 0);
        slide_samples_reset(&s_page_slide);
        slide_sample_raw(&s_page_slide, s_page_slide.pos, press_time());
        break;

    case LV_EVENT_PRESSING:
        if (!track_moved(&s_page_touch, &p))
        {
            break;
        }
        if (s_page_scrolling)
        {
            // Finger up moves the content up, clamped to its extent.
            lv_coord_t v = (lv_coord_t)(s_page_scroll - (p.y - s_page_touch.last.y));
            v = v < 0 ? 0 : (v > s_page_scroll_max ? s_page_scroll_max : v);
            if (v != s_page_scroll)
            {
                s_page_scroll = v;
                page_scroll_apply();
            }
            kinetic_track(&s_page_kinetic);
            s_page_touch.last = p;
            break;
        }
        if (!s_page_swiping)
        {
            const lv_coord_t dx = (lv_coord_t)(p.x - s_page_touch.origin.x);
            const lv_coord_t dy = (lv_coord_t)(p.y - s_page_touch.origin.y);
            if (abs_coord(dx) < abs_coord(dy) && s_page_slide.pos == 0)
            {
                // A vertical drag never closes a page; on a page taller than the screen it scrolls,
                // for the rest of this press.
                if (s_page_scroll_obj != NULL && s_page_scroll_max > 0)
                {
                    s_page_scrolling = true;
                    s_page_touch.last = p;
                }
                break;
            }
            s_page_swiping = true;
            // The direction it leaves in is the direction it was first pushed, unless it is
            // already on its way out one side.
            if (s_page_slide.pos == 0)
            {
                s_page_slide.hidden = dx < 0 ? -DISC_D : DISC_D;
            }
        }
        slide_track(&s_page_slide, (lv_coord_t)(s_page_slide.pos + (p.x - s_page_touch.last.x)));
        s_page_touch.last = p;
        break;

    case LV_EVENT_RELEASED:
    case LV_EVENT_PRESS_LOST:
        if (s_page_scrolling)
        {
            kinetic_release(&s_page_kinetic);
        }
        else if (s_page_swiping)
        {
            // The lift point is a sample too — see settings_panel_pull_end's caller.
            slide_track(&s_page_slide, (lv_coord_t)(s_page_slide.pos + (p.x - s_page_touch.last.x)));
            slide_release(&s_page_slide);
        }
        else if (s_page_slide.pos != 0)
        {
            slide_to(&s_page_slide, true); // grabbed mid-slide and let go without moving
        }
        else if (code == LV_EVENT_RELEASED && !s_page_touch.moved && s_page_touch.target != s_page)
        {
            // The only bubbling targets on any page are the language entries, each carrying its
            // stable id, and the benchmark's start button.
            if (s_page_kind == PAGE_LANGUAGE)
            {
                language_select((uint8_t)(uintptr_t)lv_obj_get_user_data(s_page_touch.target));
            }
#ifdef POD_DEV_TOOLS
            else if (s_page_kind == PAGE_BENCH_CONFIRM)
            {
                // Asynchronous for page_rebuild_async's reason: it deletes the page this event is
                // still being dispatched on.
                lv_async_call(bench_start_async, NULL);
            }
            else if (s_page_kind == PAGE_TOUCH)
            {
                touch_action((uintptr_t)lv_obj_get_user_data(s_page_touch.target));
            }
#endif
        }
        break;

    default:
        break;
    }
}

// `hide_panel` false only for the render benchmark's "page over panel" scenario, which keeps
// measuring the overlap the application no longer draws.
static void page_open_ex(page_t kind, bool hide_panel)
{
    if (s_page != NULL)
    {
        return;
    }
    s_page_kind = kind;
    s_page_scroll_obj = NULL;
    s_page_scrollbar = NULL;
    s_page = disc_create();
    lv_obj_add_event_cb(s_page, page_event_cb, LV_EVENT_ALL, NULL);

    s_page_slide = (slide_t){
        .obj = s_page,
        .horizontal = true,
        .hidden = DISC_D, // arrives from the right
        .settled = page_settled,
    };
    page_build(kind);
    // Appears at once — only the swipe that closes it animates (user, 2026-09-25).
    slide_apply(&s_page_slide, 0);
    if (hide_panel && !panel_hide_under_page())
    {
        // No panel was showing, so the main screen is what this page would slide over.
        s_page_covered_main = true;
        main_screen_set_covered(true);
    }
}

static void page_open(page_t kind)
{
    page_open_ex(kind, true);
}

static lv_obj_t *page_column(lv_coord_t gap)
{
    lv_obj_t *col = bare_obj(s_page);
    lv_obj_set_size(col, PAGE_W, LV_SIZE_CONTENT);
    lv_obj_center(col);
    lv_obj_set_flex_flow(col, LV_FLEX_FLOW_COLUMN);
    lv_obj_set_flex_align(col, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
    lv_obj_set_style_pad_row(col, gap, LV_PART_MAIN);
    // A slider knob is taller than its track, so it overhangs the slider's own box. Inside the
    // column that overhang is clipped at the column's edge, which cut the last knob in half on
    // hardware; the padding gives it room, and the slider's enlarged touch area with it.
    lv_obj_set_style_pad_ver(col, 20, LV_PART_MAIN);
    lv_obj_clear_flag(col, LV_OBJ_FLAG_CLICKABLE);
    // LVGL bubbles an event only while each ancestor carries this flag too, so without it a tap on
    // a language entry stopped here and never reached page_event_cb (hardware, 2026-09-25).
    lv_obj_add_flag(col, LV_OBJ_FLAG_EVENT_BUBBLE);
    return col;
}

static void page_title(lv_obj_t *col, str_id_t id)
{
    lv_obj_t *t = text_label(col, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(t, tr(id));
    lv_obj_set_style_pad_bottom(t, 8, LV_PART_MAIN);
}

// --- Display page -----------------------------------------------------------------------------

// What "Dim after" offers, shortest first, with "never" at the far end of the slider — further
// right means dimming later, and never is the latest of all.
//
// "Never" deliberately overlaps idle brightness at 100% (both switch dimming off): it turns the
// feature off WITHOUT losing the chosen idle level, so re-enabling it later restores that level
// (user, 2026-09-25).
static const uint16_t s_timeout_steps_s[] = {10, 15, 30, 60, 120, 300, 600, 0};
#define TIMEOUT_STEPS (sizeof(s_timeout_steps_s) / sizeof(s_timeout_steps_s[0]))

static lv_obj_t *s_timeout_caption;

static uint8_t timeout_step_of(uint16_t seconds)
{
    if (seconds == 0u)
    {
        return (uint8_t)(TIMEOUT_STEPS - 1u);
    }
    // The closest step, so a value set from elsewhere still lands somewhere sensible.
    uint8_t best = 0;
    uint16_t best_diff = UINT16_MAX;
    for (uint8_t i = 0; i < TIMEOUT_STEPS - 1u; i++)
    {
        const uint16_t d = (uint16_t)(seconds > s_timeout_steps_s[i] ? seconds - s_timeout_steps_s[i]
                                                                    : s_timeout_steps_s[i] - seconds);
        if (d < best_diff)
        {
            best_diff = d;
            best = i;
        }
    }
    return best;
}

static void timeout_caption_update(void)
{
    const uint16_t s = pod_settings()->idle_dim_timeout_s;
    if (s == 0u)
    {
        lv_label_set_text_fmt(s_timeout_caption, "%s  %s", tr(STR_DIM_AFTER), tr(STR_NEVER));
    }
    else if (s < 60u)
    {
        lv_label_set_text_fmt(s_timeout_caption, "%s  %u s", tr(STR_DIM_AFTER), (unsigned)s);
    }
    else
    {
        lv_label_set_text_fmt(s_timeout_caption, "%s  %u min", tr(STR_DIM_AFTER), (unsigned)(s / 60u));
    }
}

typedef enum
{
    SLIDER_BRIGHTNESS = 0,
    SLIDER_DIM,
    SLIDER_TIMEOUT,
} slider_kind_t;

static void slider_event_cb(lv_event_t *e)
{
    lv_obj_t *slider = lv_event_get_target(e);
    const slider_kind_t kind = (slider_kind_t)(uintptr_t)lv_event_get_user_data(e);
    const lv_event_code_t code = lv_event_get_code(e);
    const int32_t v = lv_slider_get_value(slider);

    if (code == LV_EVENT_VALUE_CHANGED || code == LV_EVENT_PRESSED)
    {
        switch (kind)
        {
        case SLIDER_BRIGHTNESS:
            // Live: the setting IS the normal brightness, so the panel shows it at the next tick.
            pod_settings_set_brightness((uint8_t)v);
            break;
        case SLIDER_DIM:
            pod_settings_set_dim_brightness((uint8_t)v);
            // Show what idling will look like while the finger is on it; the panel returns to
            // normal on release, since a touch is by definition not idle.
            lv_port_backlight_preview(lv_port_idle_level_bp(pod_settings()->brightness, (uint8_t)v));
            break;
        case SLIDER_TIMEOUT:
            pod_settings_set_idle_dim_timeout_s(s_timeout_steps_s[v]);
            timeout_caption_update();
            break;
        }
    }
    else if ((code == LV_EVENT_RELEASED || code == LV_EVENT_PRESS_LOST) && kind == SLIDER_DIM)
    {
        lv_port_backlight_preview(-1);
    }
}

// Just a track and a knob: the user asked for no numbers on the brightness sliders, and the
// timeout's value is in its caption.
static lv_obj_t *page_slider(lv_obj_t *col, int32_t min, int32_t max, int32_t value, slider_kind_t kind)
{
    lv_obj_t *s = lv_slider_create(col);
    lv_obj_remove_style_all(s);
    lv_obj_set_size(s, SLIDER_W, 12);
    lv_slider_set_range(s, min, max);
    lv_slider_set_value(s, value, LV_ANIM_OFF);

    lv_obj_set_style_radius(s, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(s, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(s, LV_OPA_COVER, LV_PART_MAIN);

    lv_obj_set_style_radius(s, LV_RADIUS_CIRCLE, LV_PART_INDICATOR);
    lv_obj_set_style_bg_color(s, AURIS_COLOR_ACCENT, LV_PART_INDICATOR);
    lv_obj_set_style_bg_opa(s, LV_OPA_COVER, LV_PART_INDICATOR);

    lv_obj_set_style_radius(s, LV_RADIUS_CIRCLE, LV_PART_KNOB);
    lv_obj_set_style_bg_color(s, AURIS_COLOR_ON_SURFACE, LV_PART_KNOB);
    lv_obj_set_style_bg_opa(s, LV_OPA_COVER, LV_PART_KNOB);
    lv_obj_set_style_pad_all(s, 10, LV_PART_KNOB); // a 32 px knob on a 12 px track

    // A finger aims at the knob, not at a 12 px line: most of the row answers.
    lv_obj_set_ext_click_area(s, 18);
    lv_obj_add_event_cb(s, slider_event_cb, LV_EVENT_ALL, (void *)(uintptr_t)kind);
    return s;
}

static void page_caption(lv_obj_t *col, const char *text)
{
    lv_obj_t *c = text_label(col, &auris_text_18, AURIS_COLOR_CAPTION);
    lv_label_set_text(c, text);
    lv_obj_set_style_pad_top(c, 10, LV_PART_MAIN);
}

static void page_build_display(void)
{
    const pod_settings_values_t *s = pod_settings();
    lv_obj_t *col = page_column(14);

    page_title(col, STR_DISPLAY);

    page_caption(col, tr(STR_BRIGHTNESS));
    page_slider(col, 0, POD_PERCENT_MAX, s->brightness, SLIDER_BRIGHTNESS);

    // All the way right is 100% of the brightness above: idling changes nothing.
    page_caption(col, tr(STR_IDLE_BRIGHTNESS));
    page_slider(col, 0, POD_PERCENT_MAX, s->dim_brightness, SLIDER_DIM);

    s_timeout_caption = text_label(col, &auris_text_18, AURIS_COLOR_CAPTION);
    lv_obj_set_style_pad_top(s_timeout_caption, 10, LV_PART_MAIN);
    timeout_caption_update();
    page_slider(col, 0, (int32_t)TIMEOUT_STEPS - 1, timeout_step_of(s->idle_dim_timeout_s), SLIDER_TIMEOUT);
}

// --- Language page ----------------------------------------------------------------------------

static void page_build_language(void)
{
    lv_obj_t *col = page_column(16);
    page_title(col, STR_LANGUAGE);

    for (uint8_t i = 0; i < i18n_language_count(); i++)
    {
        const i18n_language_t *lang = i18n_language_at(i);
        const bool current = (lang->id == i18n_language());

        lv_obj_t *item = bare_obj(col);
        lv_obj_set_size(item, 240, 60);
        lv_obj_set_style_radius(item, LV_RADIUS_CIRCLE, LV_PART_MAIN);
        lv_obj_set_style_bg_color(item, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
        lv_obj_set_style_bg_color(item, AURIS_COLOR_PANEL_BUTTON_PRESSED, LV_STATE_PRESSED);
        lv_obj_set_style_bg_opa(item, LV_OPA_COVER, LV_PART_MAIN);
        if (current)
        {
            lv_obj_set_style_border_color(item, AURIS_COLOR_ACCENT, LV_PART_MAIN);
            lv_obj_set_style_border_width(item, 3, LV_PART_MAIN);
        }
        // Bubbling, so a sideways swipe that starts on an entry still closes the page; the tap
        // itself is recognised in page_event_cb, by distance.
        lv_obj_add_flag(item, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_EVENT_BUBBLE);
        lv_obj_set_user_data(item, (void *)(uintptr_t)lang->id);

        lv_obj_t *name = text_label(item, &auris_text_24, AURIS_COLOR_ON_SURFACE);
        lv_label_set_text(name, lang->name);
        lv_obj_center(name);
    }
}

// --- Info page --------------------------------------------------------------------------------

static void info_row(lv_obj_t *col, str_id_t caption, const char *value)
{
    lv_obj_t *c = text_label(col, &auris_text_18, AURIS_COLOR_CAPTION);
    lv_label_set_text(c, tr(caption));
    lv_obj_t *v = text_label(col, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(v, value);
    lv_obj_set_style_pad_bottom(v, 6, LV_PART_MAIN);
}

#ifdef POD_DEV_TOOLS
static void info_diagnostics(lv_obj_t *col);   // with the benchmark pages, below
static void page_scroll_if_tall(lv_obj_t *col); // ditto
#endif

static void page_build_info(void)
{
    lv_obj_t *col = page_column(2);
    page_title(col, STR_INFO);

    char text[40];
    lv_snprintf(text, sizeof(text), "%u.%u.%u", (unsigned)AURIS_POD_FIRMWARE_MAJOR,
                (unsigned)AURIS_POD_FIRMWARE_MINOR, (unsigned)AURIS_POD_FIRMWARE_PATCH);
    info_row(col, STR_FIRMWARE, text);

    lv_snprintf(text, sizeof(text), "%u", (unsigned)AURIS_PROTOCOL_VERSION);
    info_row(col, STR_PROTOCOL, text);

    // The same string the USB descriptor reports, so it can be matched against what Nexus shows.
    pico_get_unique_board_id_string(text, sizeof(text));
    info_row(col, STR_SERIAL, text);

    info_row(col, STR_HARDWARE, "RP2350 \xC2\xB7 CO5300");

#ifdef POD_DEV_TOOLS
    info_diagnostics(col);
    page_scroll_if_tall(col);
#endif
}

#ifdef POD_DEV_TOOLS
// --- Render benchmark pages (dev builds only) --------------------------------------------------
//
// English only and in the monospace font: these are developer tools, and the summary is read off
// the panel into notes, where aligned columns matter more than looks.

static void page_build_bench_confirm(void)
{
    lv_obj_t *col = page_column(16);

    lv_obj_t *t = text_label(col, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(t, "Render benchmark");

    lv_obj_t *c = text_label(col, &auris_text_18, AURIS_COLOR_CAPTION);
    lv_obj_set_width(c, 240);
    lv_label_set_long_mode(c, LV_LABEL_LONG_WRAP);
    lv_label_set_text(c, "Runs from the main screen.\nTouch is ignored until it ends.");

    lv_obj_t *start = bare_obj(col);
    lv_obj_set_size(start, 200, 60);
    lv_obj_set_style_radius(start, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(start, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_color(start, AURIS_COLOR_PANEL_BUTTON_PRESSED, LV_STATE_PRESSED);
    lv_obj_set_style_bg_opa(start, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_set_style_border_color(start, AURIS_COLOR_ACCENT, LV_PART_MAIN);
    lv_obj_set_style_border_width(start, 3, LV_PART_MAIN);
    // Bubbling, like a language entry: the tap is recognised in page_event_cb, by distance.
    lv_obj_add_flag(start, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_EVENT_BUBBLE);

    lv_obj_t *label = text_label(start, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(label, "Start");
    lv_obj_center(label);
}

// Microseconds as milliseconds with one decimal, into `out`.
static const char *ms(char *out, size_t size, uint32_t us)
{
    const uint32_t tenths = (us + 50u) / 100u;
    lv_snprintf(out, size, "%lu.%lu", (unsigned long)(tenths / 10u), (unsigned long)(tenths % 10u));
    return out;
}

// The summary: a vertical list of cards, one for the run and one per scenario, scrolled by a
// vertical drag and closed by a sideways one.
//
// The same width as the Info page's cards, PAGE_W (user, 2026-09-28). Nothing clips the list but
// the circle; RESULT_VIEW_H is the band its ends rest in, ±190 px from centre, and the content is
// padded so a card at rest never sits in the narrow part beyond it.
#define RESULT_VIEW_H 380
#define RESULT_VIEW_W PAGE_W
#define CARD_W PAGE_W
#define CARD_PAD 12
#define CARD_INNER_W (CARD_W - 2 * CARD_PAD)

// Frame-time bands, in µs: one frame of the panel's 60 Hz is good, two (30 fps) is acceptable,
// more is visibly slow. Frame times only — the split has no target of its own.
#define FRAME_GOOD_US 16700u
#define FRAME_OK_US 33300u

// Titles and captions are neutral; each value on a card has its own colour, so the eye can follow
// one quantity down the list. Frame times instead take the band colour.
#define BENCH_TITLE_COLOR lv_color_hex(0xFFFFFF)
#define BENCH_SECTION_COLOR lv_color_hex(0x7FA7D9)
#define BENCH_DRAW_COLOR lv_color_hex(0x5A9CF0)
#define BENCH_BUS_COLOR lv_color_hex(0xB080E0)
#define BENCH_ROTATE_COLOR lv_color_hex(0x50D0C0)
#define BENCH_CARD_COLOR lv_color_hex(0x262626)

// Tenths as a signed decimal with one digit, into `out`.
static const char *tenths(char *out, size_t size, int16_t v)
{
    const int32_t a = v < 0 ? -(int32_t)v : v;
    lv_snprintf(out, size, "%s%ld.%ld", v < 0 ? "-" : "", (long)(a / 10), (long)(a % 10));
    return out;
}

static lv_color_t frame_color(uint32_t us)
{
    return us <= FRAME_GOOD_US ? AURIS_STATUS_OK : (us <= FRAME_OK_US ? AURIS_STATUS_WARNING : AURIS_STATUS_ERROR);
}

static lv_obj_t *bench_card(lv_obj_t *parent)
{
    lv_obj_t *card = bare_obj(parent);
    lv_obj_set_size(card, CARD_W, LV_SIZE_CONTENT);
    lv_obj_set_style_radius(card, 18, LV_PART_MAIN);
    lv_obj_set_style_bg_color(card, BENCH_CARD_COLOR, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(card, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_set_style_pad_all(card, CARD_PAD, LV_PART_MAIN);
    lv_obj_set_flex_flow(card, LV_FLEX_FLOW_COLUMN);
    lv_obj_set_style_pad_row(card, 4, LV_PART_MAIN);
    // The drag has to reach page_event_cb whatever it starts on.
    lv_obj_add_flag(card, LV_OBJ_FLAG_EVENT_BUBBLE);
    return card;
}

static lv_obj_t *bench_text(lv_obj_t *parent, const lv_font_t *font, lv_color_t color, const char *text)
{
    lv_obj_t *l = lv_label_create(parent);
    lv_obj_set_style_text_font(l, font, LV_PART_MAIN);
    lv_obj_set_style_text_color(l, color, LV_PART_MAIN);
    lv_label_set_text(l, text);
    lv_obj_clear_flag(l, LV_OBJ_FLAG_CLICKABLE);
    return l;
}

// A row of equal cells, wrapping onto a second line when there are more than `per_row`.
static lv_obj_t *bench_row(lv_obj_t *card)
{
    lv_obj_t *row = bare_obj(card);
    lv_obj_set_size(row, CARD_INNER_W, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(row, LV_FLEX_FLOW_ROW_WRAP);
    lv_obj_set_style_pad_row(row, 6, LV_PART_MAIN);
    lv_obj_add_flag(row, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(row, LV_OBJ_FLAG_CLICKABLE);
    return row;
}

// One value under its own caption: "p95" small and grey above "79.1" large and coloured.
static void bench_cell(lv_obj_t *row, lv_coord_t w, const char *caption, const char *value, lv_color_t color)
{
    lv_obj_t *cell = bare_obj(row);
    lv_obj_set_size(cell, w, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(cell, LV_FLEX_FLOW_COLUMN);
    lv_obj_add_flag(cell, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(cell, LV_OBJ_FLAG_CLICKABLE);
    bench_text(cell, &auris_text_18, AURIS_COLOR_CAPTION, caption);
    bench_text(cell, &auris_text_24, color, value);
}

static void bench_section(lv_obj_t *card, const char *title)
{
    lv_obj_t *l = bench_text(card, &auris_text_18, BENCH_SECTION_COLOR, title);
    lv_obj_set_style_pad_top(l, 6, LV_PART_MAIN);
}

static void bench_run_card(lv_obj_t *list)
{
    lv_obj_t *card = bench_card(list);
    bench_text(card, &auris_text_24, BENCH_TITLE_COLOR, "Render benchmark");

    char version[16];
    char clock[16];
    lv_snprintf(version, sizeof(version), "%u.%u.%u", (unsigned)AURIS_POD_FIRMWARE_MAJOR,
                (unsigned)AURIS_POD_FIRMWARE_MINOR, (unsigned)AURIS_POD_FIRMWARE_PATCH);
    lv_snprintf(clock, sizeof(clock), "%lu MHz", (unsigned long)(clock_get_hz(clk_sys) / 1000000u));

    lv_obj_t *row = bench_row(card);
    bench_cell(row, CARD_INNER_W / 2, "Build", POD_BUILD_TYPE, AURIS_COLOR_ON_SURFACE);
    bench_cell(row, CARD_INNER_W / 2, "Firmware", version, AURIS_COLOR_ON_SURFACE);
    bench_cell(row, CARD_INNER_W / 2, "CPU clock", clock, AURIS_COLOR_ON_SURFACE);
    // Amber when it changed mid-run: that run's numbers mixed two conditions.
    const render_bench_service_t service = render_bench_service();
    bench_cell(row, CARD_INNER_W / 2, "Service",
               service == RENDER_BENCH_SERVICE_YES ? "Connected"
               : service == RENDER_BENCH_SERVICE_NO ? "Not connected"
                                                    : "Changed",
               service == RENDER_BENCH_SERVICE_CHANGED ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE);

    bench_section(card, "Frame time colours");
    bench_text(card, &auris_text_18, AURIS_STATUS_OK, "up to 16.7 ms (60 fps)");
    bench_text(card, &auris_text_18, AURIS_STATUS_WARNING, "up to 33.3 ms (30 fps)");
    bench_text(card, &auris_text_18, AURIS_STATUS_ERROR, "slower than 30 fps");
}

static void bench_scenario_card(lv_obj_t *list, const render_bench_result_t *r)
{
    lv_obj_t *card = bench_card(list);
    bench_text(card, &auris_text_24, BENCH_TITLE_COLOR, r->name);

    char text[32];
    lv_snprintf(text, sizeof(text), "%u frames, %luk px each", (unsigned)r->frames,
                (unsigned long)((r->px + 500u) / 1000u));
    bench_text(card, &auris_text_18, AURIS_COLOR_CAPTION, text);

    char v[12];
    bench_section(card, "Frame time, ms");
    lv_obj_t *frame = bench_row(card);
    bench_cell(frame, CARD_INNER_W / 2, "Average", ms(v, sizeof(v), r->avg_us), frame_color(r->avg_us));
    bench_cell(frame, CARD_INNER_W / 2, "95th pct", ms(v, sizeof(v), r->p95_us), frame_color(r->p95_us));
    bench_cell(frame, CARD_INNER_W / 2, "Best", ms(v, sizeof(v), r->min_us), frame_color(r->min_us));
    bench_cell(frame, CARD_INNER_W / 2, "Worst", ms(v, sizeof(v), r->max_us), frame_color(r->max_us));

    bench_section(card, "Split, ms per frame");
    lv_obj_t *split = bench_row(card);
    bench_cell(split, CARD_INNER_W / 3, "Draw", ms(v, sizeof(v), r->draw_us), BENCH_DRAW_COLOR);
    bench_cell(split, CARD_INNER_W / 3, "Bus", ms(v, sizeof(v), r->bus_us), BENCH_BUS_COLOR);
    bench_cell(split, CARD_INNER_W / 3, "Rotate", ms(v, sizeof(v), r->rotate_us), BENCH_ROTATE_COLOR);

    // Neutral: the sensor is uncalibrated, so no absolute band is honest. Compare runs instead.
    bench_section(card, "Chip temperature, \xC2\xB0" "C");
    lv_obj_t *temp = bench_row(card);
    bench_cell(temp, CARD_INNER_W / 2, "Average", tenths(v, sizeof(v), r->temp_avg_dc), AURIS_COLOR_ON_SURFACE);
    bench_cell(temp, CARD_INNER_W / 2, "Peak", tenths(v, sizeof(v), r->temp_peak_dc), AURIS_COLOR_ON_SURFACE);
}

// --- Diagnostics on the Info page (dev builds only) -----------------------------------------------
//
// Four cards — processor, clocks, memory, temperature — below the Info rows. Everything is read only
// while the page exists, once a second: the chip's registers and counters (chip_info.h), LVGL's heap
// monitor, and Core 0's temperature snapshot (temp_monitor.h). Nothing is sampled for this otherwise.
//
// One row per value, caption left and value right, at 18 px: two to a row, or a 24 px value, does
// not fit the longer (Italian) captions inside the circle. Captions are translated like the rest of
// the page, and numbers take the language's decimal separator.

#define DIAG_REFRESH_MS 1000u
#define DIAG_CARD_W 280 // the page column's full width (PAGE_W)
#define DIAG_INNER_W (DIAG_CARD_W - 2 * CARD_PAD)

// A measured clock further than this from what was configured shows amber: worth a look during an
// overclock soak (§7.2), meaningless otherwise.
#define DIAG_CLOCK_TOLERANCE_PCT 1u

enum
{
    DIAG_CPU = 0,
    DIAG_VOLTAGE,
    DIAG_UPTIME,
    DIAG_RESET,
    DIAG_USB,
    DIAG_FLASH,
    DIAG_BUS,
    DIAG_HEAP,
    DIAG_FRAG,
    DIAG_TEMP_NOW,
    DIAG_TEMP_AVG5,
    DIAG_TEMP_PEAK5,
    DIAG_TEMP_BOOT,
    DIAG_COUNT
};

static lv_obj_t *s_diag_value[DIAG_COUNT];
static lv_timer_t *s_diag_timer;

// `value` in units of 10^-decimals, with the language's separator: fixed(.., 2201, 1) is "220.1"
// or "220,1".
static const char *fixed(char *out, size_t size, int32_t value, unsigned decimals)
{
    int32_t scale = 1;
    for (unsigned i = 0; i < decimals; i++)
    {
        scale *= 10;
    }
    const int32_t a = value < 0 ? -value : value;
    if (decimals == 0u)
    {
        lv_snprintf(out, size, "%s%ld", value < 0 ? "-" : "", (long)a);
    }
    else
    {
        lv_snprintf(out, size, "%s%ld%s%0*ld", value < 0 ? "-" : "", (long)(a / scale), tr(STR_DECIMAL_SEPARATOR),
                    (int)decimals, (long)(a % scale));
    }
    return out;
}

static void set_value(unsigned which, const char *text, lv_color_t color)
{
    lv_label_set_text(s_diag_value[which], text);
    lv_obj_set_style_text_color(s_diag_value[which], color, LV_PART_MAIN);
}

// A measured clock in kHz, as MHz with one decimal, amber if it strays from the configured one.
static void set_clock(unsigned which, uint32_t measured_khz, uint32_t expected_hz)
{
    char num[16];
    char text[24];
    lv_snprintf(text, sizeof(text), "%s MHz", fixed(num, sizeof(num), (int32_t)(measured_khz / 100u), 1));
    const uint32_t expected_khz = expected_hz / 1000u;
    const uint32_t diff = measured_khz > expected_khz ? measured_khz - expected_khz : expected_khz - measured_khz;
    const bool off = diff * 100u > expected_khz * DIAG_CLOCK_TOLERANCE_PCT;
    set_value(which, text, off ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE);
}

static void set_mhz(unsigned which, uint32_t hz)
{
    char num[16];
    char text[24];
    lv_snprintf(text, sizeof(text), "%s MHz", fixed(num, sizeof(num), (int32_t)(hz / 100000u), 1));
    set_value(which, text, AURIS_COLOR_ON_SURFACE);
}

static void set_celsius(unsigned which, bool valid, int16_t dc)
{
    char num[16];
    char text[24];
    if (!valid)
    {
        set_value(which, "-", AURIS_COLOR_ON_SURFACE);
        return;
    }
    lv_snprintf(text, sizeof(text), "%s \xC2\xB0" "C", fixed(num, sizeof(num), dc, 1));
    set_value(which, text, AURIS_COLOR_ON_SURFACE);
}

static const str_id_t s_reset_text[] = {
    [CHIP_RESET_POWER_ON] = STR_RESET_POWER_ON, [CHIP_RESET_BROWN_OUT] = STR_RESET_BROWN_OUT,
    [CHIP_RESET_WATCHDOG] = STR_RESET_WATCHDOG, [CHIP_RESET_SOFTWARE] = STR_RESET_SOFTWARE,
    [CHIP_RESET_PIN] = STR_RESET_PIN,           [CHIP_RESET_DEBUG] = STR_RESET_DEBUG,
    [CHIP_RESET_GLITCH] = STR_RESET_GLITCH,     [CHIP_RESET_OTHER] = STR_RESET_OTHER,
};

static void diag_refresh(lv_timer_t *timer)
{
    (void)timer;
    char num[16];
    char text[32];

    chip_info_t chip;
    chip_info_read(&chip);

    set_clock(DIAG_CPU, chip.cpu_khz_measured, chip.cpu_hz_configured);
    if (chip.core_mv != 0u)
    {
        lv_snprintf(text, sizeof(text), "%s V", fixed(num, sizeof(num), chip.core_mv / 10, 2));
        set_value(DIAG_VOLTAGE, text, AURIS_COLOR_ON_SURFACE);
    }
    else
    {
        set_value(DIAG_VOLTAGE, "?", AURIS_STATUS_WARNING);
    }

    // hh:mm:ss, with days in front once it passes 24 hours.
    const uint32_t s = (uint32_t)(chip.uptime_us / 1000000u);
    const uint32_t days = s / 86400u;
    if (days != 0u)
    {
        lv_snprintf(text, sizeof(text), "%lu%s %02lu:%02lu:%02lu", (unsigned long)days, tr(STR_DAY_SUFFIX),
                    (unsigned long)((s / 3600u) % 24u), (unsigned long)((s / 60u) % 60u), (unsigned long)(s % 60u));
    }
    else
    {
        lv_snprintf(text, sizeof(text), "%02lu:%02lu:%02lu", (unsigned long)(s / 3600u),
                    (unsigned long)((s / 60u) % 60u), (unsigned long)(s % 60u));
    }
    set_value(DIAG_UPTIME, text, AURIS_COLOR_ON_SURFACE);

    // A timeout means a core stopped beating (§3.4), which is the one reason worth flagging.
    set_value(DIAG_RESET, tr(s_reset_text[chip.last_reset]),
              chip.last_reset == CHIP_RESET_WATCHDOG ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE);

    set_clock(DIAG_USB, chip.usb_khz_measured, 48u * 1000u * 1000u);
    set_mhz(DIAG_FLASH, chip.flash_hz);
    set_mhz(DIAG_BUS, chip.display_bus_hz);

    lv_mem_monitor_t mem;
    lv_mem_monitor(&mem);
    lv_snprintf(text, sizeof(text), "%u %%", (unsigned)mem.used_pct);
    set_value(DIAG_HEAP, text, AURIS_COLOR_ON_SURFACE);
    lv_snprintf(text, sizeof(text), "%u %%", (unsigned)mem.frag_pct);
    set_value(DIAG_FRAG, text, AURIS_COLOR_ON_SURFACE);

    temp_monitor_stats_t t;
    temp_monitor_read(&t);
    set_celsius(DIAG_TEMP_NOW, t.valid, t.now_dc);
    set_celsius(DIAG_TEMP_AVG5, t.valid, t.avg5_dc);
    set_celsius(DIAG_TEMP_PEAK5, t.valid, t.peak5_dc);
    set_celsius(DIAG_TEMP_BOOT, t.valid, t.boot_peak_dc);
}

// The timer lives exactly as long as the section: deleting the page, by whichever path, deletes it.
static void diag_section_deleted(lv_event_t *e)
{
    (void)e;
    if (s_diag_timer != NULL)
    {
        lv_timer_del(s_diag_timer);
        s_diag_timer = NULL;
    }
}

static lv_obj_t *diag_card(lv_obj_t *col, str_id_t title)
{
    lv_obj_t *card = bench_card(col);
    lv_obj_set_width(card, DIAG_CARD_W);
    lv_obj_t *t = bench_text(card, &auris_text_18, BENCH_SECTION_COLOR, tr(title));
    lv_obj_set_style_pad_bottom(t, 2, LV_PART_MAIN);
    return card;
}

// One "caption ........ value" line; returns the value label.
static lv_obj_t *diag_row(lv_obj_t *card, str_id_t caption)
{
    lv_obj_t *row = bare_obj(card);
    lv_obj_set_size(row, DIAG_INNER_W, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(row, LV_FLEX_FLOW_ROW);
    lv_obj_set_flex_align(row, LV_FLEX_ALIGN_SPACE_BETWEEN, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
    lv_obj_add_flag(row, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(row, LV_OBJ_FLAG_CLICKABLE);
    bench_text(row, &auris_text_18, AURIS_COLOR_CAPTION, tr(caption));
    return bench_text(row, &auris_text_18, AURIS_COLOR_ON_SURFACE, "-");
}

static void info_diagnostics(lv_obj_t *page_col)
{
    // Its own column, for the spacing: the Info rows above sit 2 px apart, cards need more.
    lv_obj_t *col = bare_obj(page_col);
    lv_obj_set_size(col, DIAG_CARD_W, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(col, LV_FLEX_FLOW_COLUMN);
    lv_obj_set_style_pad_row(col, 10, LV_PART_MAIN);
    lv_obj_set_style_pad_top(col, 14, LV_PART_MAIN);
    lv_obj_add_flag(col, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(col, LV_OBJ_FLAG_CLICKABLE);

    lv_obj_t *cpu = diag_card(col, STR_DIAG_PROCESSOR);
    s_diag_value[DIAG_CPU] = diag_row(cpu, STR_CPU_CLOCK);
    s_diag_value[DIAG_VOLTAGE] = diag_row(cpu, STR_CORE_VOLTAGE);
    s_diag_value[DIAG_UPTIME] = diag_row(cpu, STR_UPTIME);
    s_diag_value[DIAG_RESET] = diag_row(cpu, STR_LAST_RESET);

    lv_obj_t *clocks = diag_card(col, STR_DIAG_CLOCKS);
    s_diag_value[DIAG_USB] = diag_row(clocks, STR_USB_CLOCK);
    s_diag_value[DIAG_FLASH] = diag_row(clocks, STR_FLASH_CLOCK);
    s_diag_value[DIAG_BUS] = diag_row(clocks, STR_DISPLAY_BUS);

    lv_obj_t *mem = diag_card(col, STR_DIAG_MEMORY);
    s_diag_value[DIAG_HEAP] = diag_row(mem, STR_UI_HEAP);
    s_diag_value[DIAG_FRAG] = diag_row(mem, STR_FRAGMENTATION);

    lv_obj_t *temp = diag_card(col, STR_DIAG_TEMPERATURE);
    s_diag_value[DIAG_TEMP_NOW] = diag_row(temp, STR_TEMP_NOW);
    s_diag_value[DIAG_TEMP_BOOT] = diag_row(temp, STR_TEMP_BOOT_PEAK);
    s_diag_value[DIAG_TEMP_AVG5] = diag_row(temp, STR_TEMP_AVG5);
    s_diag_value[DIAG_TEMP_PEAK5] = diag_row(temp, STR_TEMP_PEAK5);
    lv_obj_add_event_cb(temp, diag_section_deleted, LV_EVENT_DELETE, NULL);

    diag_refresh(NULL);
    s_diag_timer = lv_timer_create(diag_refresh, DIAG_REFRESH_MS, NULL);
}

// A page_column page taller than the screen scrolls, through page_event_cb's vertical drag. Its
// window is the middle 380 px of the disc, where the circle is still wide enough for the column.
#define PAGE_VIEW_H 380
#define PAGE_SCROLL_EXTRA 60

static void page_scroll_if_tall(lv_obj_t *col)
{
    lv_obj_update_layout(col);
    const lv_coord_t h = lv_obj_get_height(col);
    if (h <= PAGE_VIEW_H)
    {
        return;
    }
    // Centred, a column of height h reaches h/2 either side of the middle; this offset puts its
    // top at the window's top instead, and scrolling moves it up from there.
    s_page_scroll_obj = col;
    s_page_scroll = 0;
    s_page_scroll_base_y = (lv_coord_t)(h / 2 - PAGE_VIEW_H / 2);
    // A little past the end, so the last card can be brought up towards the middle, where the circle
    // is widest, rather than stopping at the window's bottom edge (user, 2026-09-28).
    s_page_scroll_max = (lv_coord_t)(h - PAGE_VIEW_H + PAGE_SCROLL_EXTRA);
    page_scroll_enable();
}

// --- Touch page (dev builds only) -----------------------------------------------------------------
//
// TEMPORARY, for the first-tap-lost investigation (docs/clipboard/pod-first-tap-lost.md); goes with
// the branch it lives on. English only, like the benchmark. Counters and a live read-back of the
// controller's registers, refreshed once a second while the page is open; the wake record, which
// keeps what the first interrupts after a long silence looked like; and three controls.

enum
{
    TOUCH_IRQ = 0,
    TOUCH_READS,
    TOUCH_EMPTY,
    TOUCH_RECOVERED,
    TOUCH_LATENCY,
    TOUCH_NACK_READS,
    TOUCH_WAKE_HEAD,
    TOUCH_ISR_WAKE,
    TOUCH_PROBE_TICKS,
    TOUCH_PROBE_EPISODES,
    TOUCH_PROBE_LENGTH,
    TOUCH_PROBE_GAP,
    TOUCH_VALUE_COUNT
};

enum
{
    TOUCH_ACTION_NONE = 0,
    TOUCH_ACTION_KEEP_ACTIVE,
    TOUCH_ACTION_RESET,
    TOUCH_ACTION_CLEAR,
    TOUCH_ACTION_PROBE,
    TOUCH_ACTION_FAST_MONITOR,
};

// The probe's period. LVGL's loop runs every 2 ms (§5.4), so this is what the timer actually gets.
#define TOUCH_PROBE_MS 5u

static const char *const s_touch_reg_names[FT6146_DIAG_REG_COUNT] = {
    "86 G_CTRL", "87 Monitor after", "88 Active rate", "89 Monitor rate", "A4 INT mode", "A5 Power", "A0 Chip ID",
};

static lv_obj_t *s_touch_value[TOUCH_VALUE_COUNT];
static lv_obj_t *s_touch_reg_live[FT6146_DIAG_REG_COUNT];
static lv_obj_t *s_touch_reg_wake[FT6146_DIAG_REG_COUNT];
static lv_obj_t *s_touch_wake_event[FT6146_WAKE_EVENTS];
static lv_obj_t *s_touch_status;
static lv_obj_t *s_touch_probe_label;
static lv_timer_t *s_touch_timer;
static lv_timer_t *s_probe_timer;

static void probe_timer_cb(lv_timer_t *timer)
{
    (void)timer;
    ft6146_probe_tick();
}

static void probe_stop(void)
{
    if (s_probe_timer != NULL)
    {
        lv_timer_del(s_probe_timer);
        s_probe_timer = NULL;
    }
}

static lv_obj_t *touch_row(lv_obj_t *card, const char *caption)
{
    lv_obj_t *row = bare_obj(card);
    lv_obj_set_size(row, DIAG_INNER_W, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(row, LV_FLEX_FLOW_ROW);
    lv_obj_set_flex_align(row, LV_FLEX_ALIGN_SPACE_BETWEEN, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
    lv_obj_add_flag(row, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(row, LV_OBJ_FLAG_CLICKABLE);
    bench_text(row, &auris_text_18, AURIS_COLOR_CAPTION, caption);
    return bench_text(row, &auris_text_18, AURIS_COLOR_ON_SURFACE, "-");
}

static void touch_card_title(lv_obj_t *card, const char *title)
{
    lv_obj_t *t = bench_text(card, &auris_text_18, BENCH_SECTION_COLOR, title);
    lv_obj_set_style_pad_bottom(t, 2, LV_PART_MAIN);
}

static void touch_refresh(lv_timer_t *timer)
{
    (void)timer;
    char text[40];

    ft6146_stats_t st;
    ft6146_get_stats(&st);
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)st.irq_count);
    lv_label_set_text(s_touch_value[TOUCH_IRQ], text);
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)st.reads);
    lv_label_set_text(s_touch_value[TOUCH_READS], text);
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)st.empty_reads);
    lv_label_set_text(s_touch_value[TOUCH_EMPTY], text);
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)st.recovered);
    lv_label_set_text(s_touch_value[TOUCH_RECOVERED], text);
    lv_snprintf(text, sizeof(text), "%lu ms", (unsigned long)st.max_latency_ms);
    lv_label_set_text(s_touch_value[TOUCH_LATENCY], text);
    const uint32_t nack_reads = ft6146_diag_nack_reads();
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)nack_reads);
    lv_label_set_text(s_touch_value[TOUCH_NACK_READS], text);
    lv_obj_set_style_text_color(s_touch_value[TOUCH_NACK_READS],
                                nack_reads != 0u ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE, LV_PART_MAIN);

    ft6146_probe_t pr;
    ft6146_get_probe(&pr);
    lv_snprintf(text, sizeof(text), "%lu / %lu", (unsigned long)pr.nack_ticks, (unsigned long)pr.ticks);
    lv_label_set_text(s_touch_value[TOUCH_PROBE_TICKS], text);
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)pr.episodes);
    lv_label_set_text(s_touch_value[TOUCH_PROBE_EPISODES], text);
    if (pr.episodes != 0u)
    {
        lv_snprintf(text, sizeof(text), "%lu (%lu-%lu) ms", (unsigned long)pr.last_ms, (unsigned long)pr.min_ms,
                    (unsigned long)pr.max_ms);
    }
    else
    {
        lv_snprintf(text, sizeof(text), "-");
    }
    lv_label_set_text(s_touch_value[TOUCH_PROBE_LENGTH], text);
    if (pr.max_gap_ms != 0u)
    {
        lv_snprintf(text, sizeof(text), "%lu (%lu-%lu) ms", (unsigned long)pr.last_gap_ms,
                    (unsigned long)pr.min_gap_ms, (unsigned long)pr.max_gap_ms);
    }
    else
    {
        lv_snprintf(text, sizeof(text), "-");
    }
    lv_label_set_text(s_touch_value[TOUCH_PROBE_GAP], text);

    uint8_t regs[FT6146_DIAG_REG_COUNT];
    const bool ok = ft6146_read_regs(regs);
    for (unsigned i = 0; i < FT6146_DIAG_REG_COUNT; i++)
    {
        lv_snprintf(text, sizeof(text), "0x%02X", (unsigned)regs[i]);
        lv_label_set_text(s_touch_reg_live[i], ok ? text : "NACK");
        // G_CTRL anything but 0 is the controller having left the state boot put it in.
        lv_obj_set_style_text_color(s_touch_reg_live[i],
                                    (!ok || (i == 0u && regs[i] != 0u)) ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE,
                                    LV_PART_MAIN);
    }

    ft6146_wake_t w;
    ft6146_get_wake(&w);
    if (!w.valid)
    {
        lv_label_set_text(s_touch_value[TOUCH_WAKE_HEAD], "none yet");
    }
    else
    {
        lv_snprintf(text, sizeof(text), "%lu s idle, %lu s ago", (unsigned long)(w.idle_ms / 1000u),
                    (unsigned long)(w.age_ms / 1000u));
        lv_label_set_text(s_touch_value[TOUCH_WAKE_HEAD], text);
    }

    ft6146_isr_wake_t iw;
    ft6146_get_isr_wake(&iw);
    if (iw.valid)
    {
        lv_snprintf(text, sizeof(text), "%lu s idle, %lu s ago, %lu edges", (unsigned long)(iw.idle_ms / 1000u),
                    (unsigned long)(iw.age_ms / 1000u), (unsigned long)iw.edges);
        lv_label_set_text(s_touch_value[TOUCH_ISR_WAKE], text);
    }
    else
    {
        lv_label_set_text(s_touch_value[TOUCH_ISR_WAKE], "none yet");
    }
    for (unsigned i = 0; i < FT6146_DIAG_REG_COUNT; i++)
    {
        if (w.valid && w.regs_ok)
        {
            lv_snprintf(text, sizeof(text), "0x%02X", (unsigned)w.regs[i]);
        }
        lv_label_set_text(s_touch_reg_wake[i], (w.valid && w.regs_ok) ? text : (w.valid ? "NACK" : "-"));
        lv_obj_set_style_text_color(s_touch_reg_wake[i],
                                    (w.valid && (!w.regs_ok || (i == 0u && w.regs[i] != 0u))) ? AURIS_STATUS_WARNING
                                                                                              : AURIS_COLOR_ON_SURFACE,
                                    LV_PART_MAIN);
    }
    for (unsigned i = 0; i < FT6146_WAKE_EVENTS; i++)
    {
        if (i < w.count)
        {
            const ft6146_wake_event_t *ev = &w.events[i];
            if (ev->td == 0xFFu)
            {
                lv_snprintf(text, sizeof(text), "+%lu ms  NACK  x%u", (unsigned long)ev->at_ms, (unsigned)ev->edges);
            }
            else
            {
                lv_snprintf(text, sizeof(text), "+%lu td%u ev%u %u,%u%s", (unsigned long)ev->at_ms, (unsigned)ev->td,
                            (unsigned)ev->event, (unsigned)ev->x, (unsigned)ev->y, ev->edges > 1u ? " x2+" : "");
            }
            lv_label_set_text(s_touch_wake_event[i], text);
            // The first report showing no contact is hypothesis 3 in the act.
            lv_obj_set_style_text_color(s_touch_wake_event[i],
                                        ev->td == 1u ? AURIS_COLOR_ON_SURFACE : AURIS_STATUS_WARNING, LV_PART_MAIN);
        }
        else
        {
            lv_label_set_text(s_touch_wake_event[i], "-");
            lv_obj_set_style_text_color(s_touch_wake_event[i], AURIS_COLOR_CAPTION, LV_PART_MAIN);
        }
    }
}

static void touch_section_deleted(lv_event_t *e)
{
    (void)e;
    if (s_touch_timer != NULL)
    {
        lv_timer_del(s_touch_timer);
        s_touch_timer = NULL;
    }
    probe_stop(); // the probe never outlives the page
}

static lv_obj_t *touch_button(lv_obj_t *col, const char *label, uintptr_t action)
{
    lv_obj_t *b = bare_obj(col);
    lv_obj_set_size(b, 220, 56);
    lv_obj_set_style_radius(b, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON_PRESSED, LV_STATE_PRESSED);
    lv_obj_set_style_bg_opa(b, LV_OPA_COVER, LV_PART_MAIN);
    // Bubbling, like a language entry: the tap is recognised in page_event_cb, by distance.
    lv_obj_add_flag(b, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_set_user_data(b, (void *)action);
    lv_obj_t *l = text_label(b, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(l, label);
    lv_obj_center(l);
    return l;
}

static void touch_action(uintptr_t action)
{
    switch (action)
    {
    case TOUCH_ACTION_PROBE:
        if (s_probe_timer != NULL)
        {
            probe_stop();
            lv_label_set_text(s_touch_probe_label, "Probe: off");
            lv_label_set_text(s_touch_status, "Probe stopped, results kept");
        }
        else
        {
            ft6146_probe_reset();
            s_probe_timer = lv_timer_create(probe_timer_cb, TOUCH_PROBE_MS, NULL);
            lv_label_set_text(s_touch_probe_label, "Probe: ON");
            lv_label_set_text(s_touch_status, "Probing every 5 ms");
        }
        break;
    case TOUCH_ACTION_FAST_MONITOR:
        lv_label_set_text(s_touch_status, ft6146_diag_fast_monitor() ? "89 = 0x08, 87 = 0xFF written" : "Write NACKed");
        break;
    case TOUCH_ACTION_KEEP_ACTIVE:
        lv_label_set_text(s_touch_status, ft6146_diag_keep_active() ? "G_CTRL = 0 written" : "Write NACKed");
        break;
    case TOUCH_ACTION_RESET:
        ft6146_diag_reset_controller();
        lv_label_set_text(s_touch_status, "Controller reset, on its defaults");
        break;
    case TOUCH_ACTION_CLEAR:
        ft6146_diag_clear();
        lv_label_set_text(s_touch_status, "Counters and wake record cleared");
        break;
    default:
        return;
    }
    touch_refresh(NULL);
}

static void page_build_touch(void)
{
    lv_obj_t *col = page_column(10);
    bench_text(col, &auris_text_24, BENCH_TITLE_COLOR, "Touch");

    lv_obj_t *counters = bench_card(col);
    lv_obj_set_width(counters, DIAG_CARD_W);
    touch_card_title(counters, "Counters");
    s_touch_value[TOUCH_IRQ] = touch_row(counters, "Interrupts");
    s_touch_value[TOUCH_READS] = touch_row(counters, "Reads");
    s_touch_value[TOUCH_EMPTY] = touch_row(counters, "Empty reads");
    s_touch_value[TOUCH_RECOVERED] = touch_row(counters, "Recovered");
    s_touch_value[TOUCH_LATENCY] = touch_row(counters, "Max latency");
    s_touch_value[TOUCH_NACK_READS] = touch_row(counters, "NACKed reads");

    lv_obj_t *probe = bench_card(col);
    lv_obj_set_width(probe, DIAG_CARD_W);
    touch_card_title(probe, "NACK probe");
    s_touch_value[TOUCH_PROBE_TICKS] = touch_row(probe, "NACK / reads");
    s_touch_value[TOUCH_PROBE_EPISODES] = touch_row(probe, "Episodes");
    s_touch_value[TOUCH_PROBE_LENGTH] = touch_row(probe, "Length");
    s_touch_value[TOUCH_PROBE_GAP] = touch_row(probe, "Every");
    s_touch_probe_label = touch_button(col, s_probe_timer != NULL ? "Probe: ON" : "Probe: off", TOUCH_ACTION_PROBE);

    lv_obj_t *wake = bench_card(col);
    lv_obj_set_width(wake, DIAG_CARD_W);
    touch_card_title(wake, "After the last long idle");
    bench_text(wake, &auris_text_18, AURIS_COLOR_CAPTION, "Edge (ISR):");
    s_touch_value[TOUCH_ISR_WAKE] = bench_text(wake, &auris_text_18, AURIS_COLOR_ON_SURFACE, "-");
    bench_text(wake, &auris_text_18, AURIS_COLOR_CAPTION, "Reads:");
    s_touch_value[TOUCH_WAKE_HEAD] = bench_text(wake, &auris_text_18, AURIS_COLOR_ON_SURFACE, "-");
    for (unsigned i = 0; i < FT6146_WAKE_EVENTS; i++)
    {
        s_touch_wake_event[i] = bench_text(wake, &auris_text_18, AURIS_COLOR_CAPTION, "-");
    }
    for (unsigned i = 0; i < FT6146_DIAG_REG_COUNT; i++)
    {
        s_touch_reg_wake[i] = touch_row(wake, s_touch_reg_names[i]);
    }

    lv_obj_t *live = bench_card(col);
    lv_obj_set_width(live, DIAG_CARD_W);
    touch_card_title(live, "Registers now");
    for (unsigned i = 0; i < FT6146_DIAG_REG_COUNT; i++)
    {
        s_touch_reg_live[i] = touch_row(live, s_touch_reg_names[i]);
    }

    touch_button(col, "Fast monitor", TOUCH_ACTION_FAST_MONITOR);
    touch_button(col, "Keep active", TOUCH_ACTION_KEEP_ACTIVE);
    touch_button(col, "Reset chip", TOUCH_ACTION_RESET);
    touch_button(col, "Clear", TOUCH_ACTION_CLEAR);
    s_touch_status = bench_text(col, &auris_text_18, AURIS_COLOR_CAPTION, "");
    lv_obj_add_event_cb(live, touch_section_deleted, LV_EVENT_DELETE, NULL);

    touch_refresh(NULL);
    s_touch_timer = lv_timer_create(touch_refresh, DIAG_REFRESH_MS, NULL);
    page_scroll_if_tall(col);
}

static void page_build_bench_result(void)
{
    // Straight on the disc, with no clipping window: the round glass cuts whatever scrolls past the
    // edge (user, 2026-09-28).
    lv_obj_t *list = bare_obj(s_page);
    lv_obj_set_size(list, RESULT_VIEW_W, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(list, LV_FLEX_FLOW_COLUMN);
    lv_obj_set_flex_align(list, LV_FLEX_ALIGN_START, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
    lv_obj_set_style_pad_row(list, 12, LV_PART_MAIN);
    // Keeps the first card clear of the window's top edge, where the circle is narrowest, and lets
    // the last one scroll just as far up.
    lv_obj_set_style_pad_ver(list, 40, LV_PART_MAIN);
    lv_obj_add_flag(list, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(list, LV_OBJ_FLAG_CLICKABLE);

    bench_run_card(list);
    for (uint8_t i = 0; i < render_bench_result_count(); i++)
    {
        bench_scenario_card(list, render_bench_result(i));
    }

    lv_obj_update_layout(list);
    const lv_coord_t h = lv_obj_get_height(list);
    // Centred, then moved so its top rests where the old window's top was; scrolling brings its
    // bottom up to where the window's bottom was.
    lv_obj_center(list);
    s_page_scroll_obj = list;
    s_page_scroll = 0;
    s_page_scroll_base_y = (lv_coord_t)(h / 2 - RESULT_VIEW_H / 2);
    s_page_scroll_max = h > RESULT_VIEW_H ? (lv_coord_t)(h - RESULT_VIEW_H) : 0;
    page_scroll_enable();
}
#endif

static void page_build(page_t kind)
{
    switch (kind)
    {
    case PAGE_DISPLAY:
        page_build_display();
        break;
    case PAGE_LANGUAGE:
        page_build_language();
        break;
    case PAGE_INFO:
        page_build_info();
        break;
#ifdef POD_DEV_TOOLS
    case PAGE_BENCH_CONFIRM:
        page_build_bench_confirm();
        break;
    case PAGE_BENCH_RESULT:
        page_build_bench_result();
        break;
    case PAGE_TOUCH:
        page_build_touch();
        break;
#endif
    }
}

// ---------------------------------------------------------------------------------------------
// The panel
// ---------------------------------------------------------------------------------------------

static slide_t s_panel_slide;
static lv_obj_t *s_panel;
static lv_obj_t *s_content;
static lv_obj_t *s_status_icon;
static lv_obj_t *s_status_label;
static uint8_t s_status_lines = 1;
static lv_obj_t *s_scrollbar;
static lv_obj_t *s_ring_mask; // shown only while the list scrolls, see ring_mask_create

static touch_track_t s_panel_touch;

// Where the main screen's drag stood when it became a pull, so the panel starts under the finger.
static lv_coord_t s_pull_origin;

// The panel's scroll, measured UP from its bottom end: 0 shows the last buttons and the status in
// its fixed place, which is where the panel always opens (user's spec), and s_scroll_max shows the
// first ones. Scrolling is done here rather than by LVGL because the same drag has to be split
// between the list and the panel itself — see apply_panel_step.
static lv_coord_t s_scroll;
static lv_coord_t s_scroll_max;
static lv_coord_t s_content_base_y;

static void scroll_apply(void);
static kinetic_t s_panel_kinetic = {
    .value = &s_scroll,
    .max = &s_scroll_max,
    .apply = scroll_apply,
};

// Cached so a republished state that changed nothing redraws nothing.
static const char *s_shown_icon;
static char s_shown_alias[AURIS_AUDIO_ALIAS_LENGTH + 1];
static bool s_status_valid;

typedef enum
{
    BUTTON_DISPLAY = 0,
    BUTTON_ROTATE,
    BUTTON_LANGUAGE,
    BUTTON_INFO,
#ifdef POD_DEV_TOOLS
    BUTTON_BENCH,
    BUTTON_TOUCH, // TEMPORARY: first-tap-lost investigation
#endif
} button_t;

// The buttons in display order. `icon` NULL: a developer tool with no glyph of its own, labelled
// with `label` instead.
typedef struct
{
    const char *icon;
    button_t which;
    const char *label;
} button_def_t;

static const button_def_t s_buttons[] = {
    {AURIS_ICON_DISPLAY, BUTTON_DISPLAY, NULL},
    {AURIS_ICON_ROTATE, BUTTON_ROTATE, NULL},
    {AURIS_ICON_LANGUAGE, BUTTON_LANGUAGE, NULL},
    {AURIS_ICON_INFO, BUTTON_INFO, NULL},
#ifdef POD_DEV_TOOLS
    {NULL, BUTTON_BENCH, "BENCH"},
    {NULL, BUTTON_TOUCH, "TOUCH"},
#endif
};
#define BUTTON_COUNT (sizeof(s_buttons) / sizeof(s_buttons[0]))

// One flex row per line of buttons; at most one row per button.
static lv_obj_t *s_rows[BUTTON_COUNT];
static uint8_t s_row_count;
static uint8_t s_buttons_per_row;
static uint8_t s_top_row_buttons;

static void scroll_apply(void)
{
    lv_obj_set_y(s_content, (lv_coord_t)(s_content_base_y + s_scroll));

    // s_scroll counts up from the list's bottom end; the scrollbar counts from its top.
    scrollbar_update(s_scrollbar, (lv_coord_t)(s_scroll_max - s_scroll), s_scroll_max, lv_obj_get_height(s_content));
}

static int32_t isqrt(int32_t v)
{
    int32_t r = 0;
    while ((r + 1) * (r + 1) <= v)
    {
        r++;
    }
    return r;
}

// How far from the panel's centre a row of `columns` buttons may sit, up or down, with every one
// of its buttons whole inside the circle (less RIM_MARGIN): about 116 px for three, 160 for two,
// 173 for one. The outermost button is the one that meets the rim first.
static lv_coord_t row_reach(uint8_t columns)
{
    const int32_t x = (int32_t)(columns - 1u) * BUTTON_PITCH / 2;
    const int32_t r = DISC_D / 2 - RIM_MARGIN - BUTTON_D / 2;
    return (lv_coord_t)isqrt(r * r - x * x);
}

// Places the rows and the status inside the scrolling content, and works out how far it scrolls.
// Everything is anchored at the bottom (user, 2026-09-28): with the scroll at its bottom end — where
// the panel opens, and where a list that fits always stays — the status sits exactly where the main
// screen's name does, a second line of it pushing the first up as there. The rows sit above it:
// centred on the circle when they fit, stacked up from the status when they scroll (below).
//
// There is no clipping window: the content is a child of the disc, so the round glass itself cuts
// whatever lies past the edge. A list scrolls only when its top row, at rest, would sit further up
// than that row's reach (row_reach); scrolling to the other end brings it down exactly that far.
//
// Coordinates below are relative to the panel's centre, in the rest position.
static void panel_layout(void)
{
    const bool icon = !lv_obj_has_flag(s_status_icon, LV_OBJ_FLAG_HIDDEN);
    lv_coord_t status_top;
    lv_coord_t status_bottom;
    if (icon)
    {
        const lv_coord_t h = lv_font_get_line_height(&auris_icons_48);
        status_top = (lv_coord_t)(STATUS_Y - h / 2);
        status_bottom = (lv_coord_t)(status_top + h);
    }
    else
    {
        // settings_panel_set_status's alignment, expressed as edges.
        const lv_coord_t line_h = lv_font_get_line_height(&auris_text_24);
        const lv_coord_t h = (lv_coord_t)(s_status_lines * line_h);
        const lv_coord_t centre = (lv_coord_t)(STATUS_Y - ((s_status_lines - 1) * line_h) / 2);
        status_top = (lv_coord_t)(centre - h / 2);
        status_bottom = (lv_coord_t)(status_top + h);
    }

    // The lowest the bottom row may sit: one gap above the status. A list that scrolls rests there.
    const lv_coord_t lowest_y = (lv_coord_t)(status_top - BUTTON_GAP - BUTTON_D / 2);
    const lv_coord_t rise = (lv_coord_t)((s_row_count - 1) * BUTTON_PITCH);
    const lv_coord_t reach = row_reach(s_top_row_buttons);

    // A list that fits is instead centred on its full rows — every row but a shorter top one — so
    // the widest part of the layout sits across the widest part of the circle (user, 2026-09-28):
    // 2 + 3 puts the three on the centre line, 2 + 2 straddles it. Never lower than the status
    // allows; if that leaves the top row past its reach, the list scrolls and rests at the bottom.
    const uint8_t full_rows = (uint8_t)(s_top_row_buttons < s_buttons_per_row ? s_row_count - 1u : s_row_count);
    lv_coord_t bottom_row_y = (lv_coord_t)((full_rows - 1) * BUTTON_PITCH / 2);
    if (bottom_row_y > lowest_y || bottom_row_y - rise < -reach)
    {
        bottom_row_y = lowest_y;
    }
    const lv_coord_t top_row_y = (lv_coord_t)(bottom_row_y - rise);
    const lv_coord_t content_top = (lv_coord_t)(top_row_y - BUTTON_D / 2);

    lv_obj_set_height(s_content, (lv_coord_t)(status_bottom - content_top));
    for (uint8_t i = 0; i < s_row_count; i++)
    {
        // s_rows is in display order, top first.
        const lv_coord_t y = (lv_coord_t)(top_row_y + i * BUTTON_PITCH - BUTTON_D / 2);
        lv_obj_align(s_rows[i], LV_ALIGN_TOP_MID, 0, (lv_coord_t)(y - content_top));
    }
    lv_obj_align(s_status_label, LV_ALIGN_TOP_MID, 0, (lv_coord_t)(status_top - content_top));
    lv_obj_align(s_status_icon, LV_ALIGN_TOP_MID, 0, (lv_coord_t)(status_top - content_top));

    s_scroll_max = top_row_y < -reach ? (lv_coord_t)(-reach - top_row_y) : 0;
    if (s_scroll > s_scroll_max)
    {
        s_scroll = s_scroll_max;
    }
    s_content_base_y = (lv_coord_t)(DISC_D / 2 + content_top);
    if (s_scroll_max > 0)
    {
        lv_obj_clear_flag(s_ring_mask, LV_OBJ_FLAG_HIDDEN);
    }
    else
    {
        lv_obj_add_flag(s_ring_mask, LV_OBJ_FLAG_HIDDEN);
    }
    scroll_apply();
}

// Set only when a page actually hid a visible panel, so a page opened with the panel already
// closed (the benchmark's summary) never brings it back.
static bool s_panel_hidden_by_page;

static bool panel_hide_under_page(void)
{
    if (!lv_obj_has_flag(s_panel, LV_OBJ_FLAG_HIDDEN))
    {
        lv_obj_add_flag(s_panel, LV_OBJ_FLAG_HIDDEN);
        s_panel_hidden_by_page = true;
    }
    return s_panel_hidden_by_page;
}

static void panel_restore_after_page(void)
{
    if (s_panel_hidden_by_page)
    {
        s_panel_hidden_by_page = false;
        lv_obj_clear_flag(s_panel, LV_OBJ_FLAG_HIDDEN);
    }
}

static void panel_settled(bool shown)
{
    if (shown)
    {
        return;
    }
    lv_obj_add_flag(s_panel, LV_OBJ_FLAG_HIDDEN);
    kinetic_stop(&s_panel_kinetic);
    // The user has demonstrably finished: this is the moment pod_settings.h's commit policy names.
    // A no-op on Core 0 when nothing changed.
    pod_settings_request_commit();
}

static void rotate_once(void)
{
    const uint8_t q = pod_settings_set_orientation((uint8_t)(pod_settings()->orientation + 1u));
    lv_port_set_orientation(q);
}

static void button_activate(button_t which)
{
    switch (which)
    {
    case BUTTON_DISPLAY:
        page_open(PAGE_DISPLAY);
        break;
    case BUTTON_ROTATE:
        rotate_once();
        break;
    case BUTTON_LANGUAGE:
        page_open(PAGE_LANGUAGE);
        break;
    case BUTTON_INFO:
        page_open(PAGE_INFO);
        break;
#ifdef POD_DEV_TOOLS
    case BUTTON_BENCH:
        page_open(PAGE_BENCH_CONFIRM);
        break;
    case BUTTON_TOUCH:
        page_open(PAGE_TOUCH);
        break;
#endif
    }
}

// One step of finger travel on the open panel, split between the list and the panel:
//
//   finger down  the panel first comes back to fully open if it had been lifted, then the list
//                scrolls toward its first buttons;
//   finger up    the list first scrolls toward its end, and only once it is there does the panel
//                itself start moving away.
//
// So from the state the panel opens in — list at its end — a drag up closes it at once, while a
// drag down browses; and a close begun and reversed never scrolls the list by accident.
static void apply_panel_step(lv_coord_t step)
{
    lv_coord_t pos = s_panel_slide.pos;

    if (step > 0)
    {
        if (pos < 0)
        {
            const lv_coord_t take = step < -pos ? step : (lv_coord_t)-pos;
            pos = (lv_coord_t)(pos + take);
            step = (lv_coord_t)(step - take);
        }
        if (step > 0 && s_scroll < s_scroll_max)
        {
            const lv_coord_t room = (lv_coord_t)(s_scroll_max - s_scroll);
            s_scroll = (lv_coord_t)(s_scroll + (step < room ? step : room));
            scroll_apply();
        }
    }
    else if (step < 0)
    {
        if (s_scroll > 0)
        {
            const lv_coord_t take = -step < s_scroll ? (lv_coord_t)-step : s_scroll;
            s_scroll = (lv_coord_t)(s_scroll - take);
            step = (lv_coord_t)(step + take);
            scroll_apply();
        }
        pos = (lv_coord_t)(pos + step);
    }

    if (pos != s_panel_slide.pos || s_panel_slide.vel.samples > 0)
    {
        slide_track(&s_panel_slide, pos);
    }
    kinetic_track(&s_panel_kinetic);
}

static void panel_event_cb(lv_event_t *e)
{
    const lv_event_code_t code = lv_event_get_code(e);
    lv_indev_t *indev = lv_event_get_indev(e);
    if (indev == NULL)
    {
        return;
    }
    lv_point_t p;
    lv_indev_get_point(indev, &p);

    switch (code)
    {
    case LV_EVENT_PRESSED:
        // Grabbing it mid-slide stops it where it is, and the finger carries on from there.
        lv_anim_del(&s_panel_slide, slide_anim_exec);
        track_press(&s_panel_touch, e);
        kinetic_press(&s_panel_kinetic);
        s_panel_slide.from_shown = (s_panel_slide.pos == 0);
        slide_samples_reset(&s_panel_slide);
        slide_sample_raw(&s_panel_slide, s_panel_slide.pos, press_time());
        break;

    case LV_EVENT_PRESSING:
        if (!track_moved(&s_panel_touch, &p))
        {
            break;
        }
        apply_panel_step((lv_coord_t)(p.y - s_panel_touch.last.y));
        s_panel_touch.last = p;
        break;

    case LV_EVENT_RELEASED:
    case LV_EVENT_PRESS_LOST:
        if (s_panel_touch.moved)
        {
            apply_panel_step((lv_coord_t)(p.y - s_panel_touch.last.y)); // the lift point
        }
        if (s_panel_slide.pos != 0)
        {
            slide_release(&s_panel_slide);
        }
        else if (s_panel_touch.moved)
        {
            // Fully open: the drag was the list's, which may coast. Toward its end it stops there,
            // never carrying on into closing the panel.
            kinetic_release(&s_panel_kinetic);
        }
        else if (code == LV_EVENT_RELEASED && !s_panel_touch.moved && s_panel_touch.target != s_panel)
        {
            button_activate((button_t)(uintptr_t)lv_obj_get_user_data(s_panel_touch.target));
        }
        break;

    default:
        break;
    }
}

static void panel_button(lv_obj_t *row, const button_def_t *def)
{
    const char *icon = def->icon;
    const button_t which = def->which;
    lv_obj_t *b = bare_obj(row);
    lv_obj_set_size(b, BUTTON_D, BUTTON_D);
    lv_obj_set_style_radius(b, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON_PRESSED, LV_STATE_PRESSED);
    lv_obj_set_style_bg_opa(b, LV_OPA_COVER, LV_PART_MAIN);
    // Bubbling hands every press to panel_event_cb, which is what lets a drag that starts on a
    // button still scroll the list or close the panel.
    lv_obj_add_flag(b, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_set_user_data(b, (void *)(uintptr_t)which);

    // `icon` NULL: a developer tool with no glyph of its own, labelled in the monospace font.
    lv_obj_t *glyph = text_label(b, icon != NULL ? &auris_icons_48 : &lv_font_unscii_16, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(glyph, icon != NULL ? icon : def->label);
    lv_obj_center(glyph);
}

void settings_panel_init(void)
{
    // The discs move partly off screen, which would otherwise make LVGL's top layer scrollable
    // and let a drag scroll it (see disc_create).
    lv_obj_clear_flag(lv_layer_top(), LV_OBJ_FLAG_SCROLLABLE);

    s_panel = disc_create();
    lv_obj_add_event_cb(s_panel, panel_event_cb, LV_EVENT_ALL, NULL);

    // Everything that scrolls: the button rows and, last, the status. Full disc width, so rows and
    // status centre on the panel; its height and position are panel_layout's.
    s_content = bare_obj(s_panel);
    lv_obj_set_width(s_content, DISC_D);
    lv_obj_add_flag(s_content, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(s_content, LV_OBJ_FLAG_CLICKABLE);

    // As few rows as three to a row allows, the buttons spread as evenly as they go: 4 is 2 + 2,
    // 5 is 2 + 3, 7 is 1 + 3 + 3. What does not divide evenly makes the TOP row shorter, where the
    // circle is narrowest (user, 2026-09-28).
    const uint8_t n = (uint8_t)BUTTON_COUNT;
    s_row_count = (uint8_t)((n + MAX_COLUMNS - 1u) / MAX_COLUMNS);
    const uint8_t columns = (uint8_t)((n + s_row_count - 1u) / s_row_count);
    s_buttons_per_row = columns;
    s_top_row_buttons = (uint8_t)(n - (s_row_count - 1u) * columns);

    uint8_t next = 0;
    for (uint8_t r = 0; r < s_row_count; r++)
    {
        lv_obj_t *row = bare_obj(s_content);
        lv_obj_set_size(row, LV_SIZE_CONTENT, BUTTON_D);
        lv_obj_set_flex_flow(row, LV_FLEX_FLOW_ROW);
        lv_obj_set_style_pad_column(row, BUTTON_GAP, LV_PART_MAIN);
        lv_obj_add_flag(row, LV_OBJ_FLAG_EVENT_BUBBLE);
        lv_obj_clear_flag(row, LV_OBJ_FLAG_CLICKABLE);
        s_rows[r] = row;

        const uint8_t in_row = r == 0u ? s_top_row_buttons : columns;
        for (uint8_t i = 0; i < in_row; i++, next++)
        {
            panel_button(row, &s_buttons[next]);
        }
    }

    s_status_label = text_label(s_content, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_obj_set_width(s_status_label, STATUS_W);
    lv_label_set_long_mode(s_status_label, LV_LABEL_LONG_WRAP);
    lv_label_set_text(s_status_label, "");

    s_status_icon = text_label(s_content, &auris_icons_48, AURIS_STATUS_NEUTRAL);
    lv_obj_add_flag(s_status_icon, LV_OBJ_FLAG_HIDDEN);

    s_ring_mask = ring_mask_create(s_panel);
    s_scrollbar = scrollbar_create(s_panel);

    s_scroll = 0;
    panel_layout();

    s_panel_slide = (slide_t){
        .obj = s_panel,
        .horizontal = false,
        .hidden = -DISC_D, // above the screen
        .settled = panel_settled,
    };
    slide_apply(&s_panel_slide, s_panel_slide.hidden);
    lv_obj_add_flag(s_panel, LV_OBJ_FLAG_HIDDEN);
}

void settings_panel_pull_begin(lv_coord_t dy, uint32_t press_t)
{
    lv_anim_del(&s_panel_slide, slide_anim_exec);
    lv_obj_clear_flag(s_panel, LV_OBJ_FLAG_HIDDEN);

    // Always opens at the end of its list (user's spec).
    kinetic_stop(&s_panel_kinetic);
    s_scroll = 0;
    scroll_apply();

    s_panel_slide.from_shown = false;
    slide_samples_reset(&s_panel_slide);
    s_pull_origin = dy;
    // Where the finger went down, on the panel's own axis: `dy` above where the panel now starts.
    slide_sample_raw(&s_panel_slide, (lv_coord_t)(s_panel_slide.hidden - dy), press_t);
    slide_track(&s_panel_slide, s_panel_slide.hidden);
}

void settings_panel_pull_move(lv_coord_t dy)
{
    slide_track(&s_panel_slide, (lv_coord_t)(s_panel_slide.hidden + (dy - s_pull_origin)));
}

void settings_panel_pull_end(void)
{
    slide_release(&s_panel_slide);
}

void settings_panel_set_status(const char *icon, lv_color_t color, const char *alias)
{
    if (s_status_valid && icon == s_shown_icon &&
        (icon != NULL || strncmp(alias, s_shown_alias, sizeof(s_shown_alias)) == 0))
    {
        if (icon != NULL)
        {
            lv_obj_set_style_text_color(s_status_icon, color, LV_PART_MAIN);
        }
        return;
    }
    s_status_valid = true;
    s_shown_icon = icon;

    if (icon != NULL)
    {
        lv_label_set_text(s_status_icon, icon);
        lv_obj_set_style_text_color(s_status_icon, color, LV_PART_MAIN);
        lv_obj_clear_flag(s_status_icon, LV_OBJ_FLAG_HIDDEN);
        lv_obj_add_flag(s_status_label, LV_OBJ_FLAG_HIDDEN);
        panel_layout();
        return;
    }

    strncpy(s_shown_alias, alias, sizeof(s_shown_alias) - 1);
    s_shown_alias[sizeof(s_shown_alias) - 1] = '\0';

    // Same layout rule as the main screen's name: one line where it always sits, two lines grow
    // upward (§4.5) — and push the buttons up with them (panel_layout).
    char wrapped[TEXT_WRAP_MAX_OUT];
    s_status_lines = text_wrap_two_lines(s_shown_alias, &auris_text_24, STATUS_W, wrapped);
    lv_label_set_text(s_status_label, wrapped);

    lv_obj_add_flag(s_status_icon, LV_OBJ_FLAG_HIDDEN);
    lv_obj_clear_flag(s_status_label, LV_OBJ_FLAG_HIDDEN);
    panel_layout();
}

#ifdef POD_DEV_TOOLS
// ---------------------------------------------------------------------------------------------
// Render benchmark hooks
// ---------------------------------------------------------------------------------------------

static void page_drop(void)
{
    if (s_page != NULL)
    {
        lv_anim_del(&s_page_slide, slide_anim_exec);
        kinetic_stop(&s_page_kinetic);
        lv_obj_del(s_page);
        s_page = NULL;
        s_page_slide.obj = NULL;
        s_page_scroll_obj = NULL;
        s_page_scrollbar = NULL;
        page_uncover_main();
        panel_restore_after_page();
    }
}

// Confirming starts every run from the same place: the page and the panel go away at once, and
// the benchmark takes over the bare main screen (user's spec).
static void bench_start_async(void *unused)
{
    (void)unused;
    page_drop();
    settings_panel_bench_panel_hide();
    render_bench_start();
}

void settings_panel_bench_panel_at(lv_coord_t pos)
{
    lv_anim_del(&s_panel_slide, slide_anim_exec);
    lv_obj_clear_flag(s_panel, LV_OBJ_FLAG_HIDDEN);
    kinetic_stop(&s_panel_kinetic);
    s_scroll = 0;
    scroll_apply();
    slide_apply(&s_panel_slide, pos);
}

void settings_panel_bench_panel_hide(void)
{
    lv_anim_del(&s_panel_slide, slide_anim_exec);
    slide_apply(&s_panel_slide, s_panel_slide.hidden);
    lv_obj_add_flag(s_panel, LV_OBJ_FLAG_HIDDEN);
}

// The panel is left in place under the page: the benchmark keeps measuring the overlap as it did
// before pages started hiding the panel, so its results stay comparable.
void settings_panel_bench_page_open(void)
{
    page_open_ex(PAGE_INFO, false);
}

void settings_panel_bench_page_at(lv_coord_t x)
{
    if (s_page != NULL)
    {
        slide_apply(&s_page_slide, x);
    }
}

void settings_panel_bench_page_close(void)
{
    page_drop();
}

// Opened with the panel hidden, so closing it lands on the main screen rather than the panel.
void settings_panel_bench_show_results(void)
{
    page_drop();
    page_open(PAGE_BENCH_RESULT);
}
#endif
