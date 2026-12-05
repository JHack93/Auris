#include "ui/settings_panel.h"

#include <string.h>

#include "pico/unique_id.h"
#ifdef POD_DEV_TOOLS
#include "ui/dev_tools.h"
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
#include "ui/render_bench.h"
#include "ui/settings_panel_parts.h"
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

// Page content is laid out inside SETTINGS_PAGE_W (ui/settings_panel_parts.h).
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

    // The ring mask rounds the disc only while it is off its resting place (ring_mask_create). On
    // top of whatever the disc holds by then, so it is raised as it appears.
    lv_obj_t *ring = lv_obj_get_user_data(s->obj);
    const bool moving = pos != 0;
    if (moving == lv_obj_has_flag(ring, LV_OBJ_FLAG_HIDDEN))
    {
        if (moving)
        {
            lv_obj_move_foreground(ring);
            lv_obj_clear_flag(ring, LV_OBJ_FLAG_HIDDEN);
        }
        else
        {
            lv_obj_add_flag(ring, LV_OBJ_FLAG_HIDDEN);
        }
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

// A disc is a square drawn as a circle only by the round glass, which hides its corners — until the
// disc slides and they come into view, together with any content scrolled into them (hardware,
// 2026-09-28). So every disc carries a ring mask: its square box minus the circle, in the screen's
// background colour (AURIS_COLOR_BACKGROUND, so it follows a theme), laid over everything on the
// disc and shown only while the disc is off its resting place (slide_apply). At rest the glass does
// the job and the mask costs nothing.
//
// The disc itself has no radius for the same reason: at rest its corners are behind the glass, and
// while it slides the mask draws its edge. A full-screen rounded background and a 666 px rounded
// border were half of every scrolling frame's drawing time (draw profile, 2026-10-11:
// docs/pod/06-execution-budget.md §6.6).
//
// The mask draws itself (ring_mask_draw) rather than through a styled border, which LVGL can only
// make with a rounded outer edge too: two radius masks over every row for a shape that needs one
// edge. Its edge is anti-aliased from each pixel's squared distance to the centre — linear in d²
// across the one-pixel transition, close to true coverage at this radius.
#define RING_R2 DISC_D // the radius, doubled: pixel centres are odd in doubled coordinates
#define RING_HALF (DISC_D / 2)

// Per row of the top-left quadrant (rows and columns 0..RING_HALF-1, mirrored for the other three):
// columns below s_ring_aa[y] are fully mask, from there to s_ring_hole[y] the anti-aliased edge,
// from s_ring_hole[y] on the hole.
static uint8_t s_ring_aa[RING_HALF];
static uint8_t s_ring_hole[RING_HALF];
static bool s_ring_ready;

// The mask's share of a pixel, 0..255, from its doubled offsets to the centre.
static uint8_t ring_cover(int32_t dx2, int32_t dy2)
{
    const int32_t d = dx2 * dx2 + dy2 * dy2;
    const int32_t in = (RING_R2 - 1) * (RING_R2 - 1);  // radius - 0.5
    const int32_t out = (RING_R2 + 1) * (RING_R2 + 1); // radius + 0.5
    if (d <= in)
    {
        return 0;
    }
    if (d >= out)
    {
        return 255;
    }
    return (uint8_t)((d - in) * 255 / (out - in));
}

static void ring_tables_init(void)
{
    for (int32_t y = 0; y < RING_HALF; y++)
    {
        const int32_t dy2 = 2 * y + 1 - RING_R2;
        int32_t x = 0;
        while (x < RING_HALF && ring_cover(2 * x + 1 - RING_R2, dy2) == 255u)
        {
            x++;
        }
        s_ring_aa[y] = (uint8_t)x;
        while (x < RING_HALF && ring_cover(2 * x + 1 - RING_R2, dy2) != 0u)
        {
            x++;
        }
        s_ring_hole[y] = (uint8_t)x;
    }
    s_ring_ready = true;
}

// Writes the mask straight into the band being drawn: one fill per side per row, and the few edge
// pixels blended. Its box is the disc's, so local coordinates are the disc's.
static void ring_mask_draw(lv_event_t *e)
{
    lv_obj_t *m = lv_event_get_target(e);
    lv_draw_ctx_t *ctx = lv_event_get_draw_ctx(e);
    lv_area_t box;
    lv_obj_get_coords(m, &box);
    lv_area_t a;
    if (!_lv_area_intersect(&a, ctx->clip_area, &box))
    {
        return;
    }
#ifdef POD_DEV_TOOLS
    const uint32_t t0 = lv_port_draw_custom_begin(); // the draw profile's "Ring" row
#endif
    const lv_color_t color = AURIS_COLOR_BACKGROUND;
    const lv_coord_t stride = lv_area_get_width(ctx->buf_area);
    lv_color_t *buf = ctx->buf;

    for (lv_coord_t y = a.y1; y <= a.y2; y++)
    {
        const int32_t ly = y - box.y1;
        const int32_t qy = ly < RING_HALF ? ly : DISC_D - 1 - ly;
        const int32_t dy2 = 2 * ly + 1 - RING_R2;
        lv_color_t *row = buf + (int32_t)(y - ctx->buf_area->y1) * stride - ctx->buf_area->x1;

        // Left half: columns 0..aa-1 full, aa..hole-1 edge. Right half mirrors them.
        for (int side = 0; side < 2; side++)
        {
            for (int32_t q = 0; q < s_ring_hole[qy]; q++)
            {
                const int32_t lx = side == 0 ? q : DISC_D - 1 - q;
                const lv_coord_t x = (lv_coord_t)(box.x1 + lx);
                if (x < a.x1 || x > a.x2)
                {
                    continue;
                }
                if (q < s_ring_aa[qy])
                {
                    row[x] = color;
                }
                else
                {
                    row[x] = lv_color_mix(color, row[x], ring_cover(2 * lx + 1 - RING_R2, dy2));
                }
            }
        }
    }
#ifdef POD_DEV_TOOLS
    lv_port_draw_custom_end(t0);
#endif
}

static lv_obj_t *ring_mask_create(lv_obj_t *disc)
{
    if (!s_ring_ready)
    {
        ring_tables_init();
    }
    lv_obj_t *m = settings_bare_obj(disc);
    lv_obj_set_size(m, DISC_D, DISC_D);
    lv_obj_set_pos(m, 0, 0);
    lv_obj_clear_flag(m, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_add_flag(m, LV_OBJ_FLAG_HIDDEN);
    lv_obj_add_event_cb(m, ring_mask_draw, LV_EVENT_DRAW_MAIN, NULL);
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
lv_obj_t *settings_bare_obj(lv_obj_t *parent)
{
    lv_obj_t *o = lv_obj_create(parent);
    lv_obj_remove_style_all(o);
    lv_obj_clear_flag(o, LV_OBJ_FLAG_SCROLLABLE);
    return o;
}

static lv_obj_t *disc_create(void)
{
    lv_obj_t *d = settings_bare_obj(lv_layer_top());
    lv_obj_set_size(d, DISC_D, DISC_D);
    lv_obj_set_pos(d, 0, 0);
    // Square: the glass, or while sliding the ring mask, rounds it (ring_mask_create).
    lv_obj_set_style_bg_color(d, AURIS_COLOR_PANEL, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(d, LV_OPA_COVER, LV_PART_MAIN);
    // Takes every touch that lands on it, so nothing underneath reacts while it is up.
    lv_obj_add_flag(d, LV_OBJ_FLAG_CLICKABLE);
    // Never hands a drag to a scrollable ancestor. Found on hardware: a page pushed past the screen
    // edge made the top layer scrollable, LVGL scrolled it — panel and page together — and left it
    // wherever the finger stopped.
    lv_obj_clear_flag(d, LV_OBJ_FLAG_SCROLL_CHAIN);
    // The disc's user data is its ring mask; nothing taps the disc itself (page_event_cb skips it).
    lv_obj_set_user_data(d, ring_mask_create(d));
    return d;
}

lv_obj_t *settings_text_label(lv_obj_t *parent, const lv_font_t *font, lv_color_t color)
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
    PAGE_TOUCH_LOCK,
#ifdef POD_DEV_TOOLS
    PAGE_DEV_HUB, // the Dev Tools hub; the pages below open over it
    PAGE_DEV_LINK,
    PAGE_DEV_INPUT,
    PAGE_DEV_DRAW,
    PAGE_DEV_SYSTEM,
    PAGE_DEV_GESTURES, // GESTURE PROBE (temporary); the last of the dev-tools pages
    PAGE_BENCH_CONFIRM,
    PAGE_BENCH_RESULT,
#endif
} page_t;

#ifdef POD_DEV_TOOLS
static void bench_start_async(void *unused); // with the panel, below
static void hub_tap(lv_obj_t *target);     // with the hub, below
static void hub_build(void);
static bool hub_restore(void);
static void hub_drop(void);
#endif

#ifdef POD_DEV_TOOLS
// A page made of pages side by side — the benchmark summary's carousel. A sideways drag moves the
// strip between them instead of closing the page, and stops at the first and the last: leaving it
// is deliberate, through a button (user, 2026-10-11). NULL strip: the open page has none.
static struct
{
    lv_obj_t *strip;
    uint8_t count;
    uint8_t index;
    lv_coord_t x; // the strip's offset, 0 showing the first page
    velocity_t vel;
    void (*changed)(uint8_t index);
} s_pager;
static bool s_page_paging;
static void bench_result_close_async(void *unused);

static void pager_apply(lv_coord_t x)
{
    s_pager.x = x;
    lv_obj_set_x(s_pager.strip, x);
}

static void pager_anim_exec(void *var, int32_t value)
{
    (void)var;
    pager_apply((lv_coord_t)value);
}

static void pager_ready(lv_anim_t *a)
{
    (void)a;
    if (s_pager.changed != NULL)
    {
        s_pager.changed(s_pager.index);
    }
}

// To page `index`, at the slides' settling speed (input_tunables.h), the same motion a page or the
// panel finishes with.
static void pager_go(uint8_t index)
{
    lv_anim_del(&s_pager, NULL);
    s_pager.index = index;
    const lv_coord_t target = (lv_coord_t)(-(int32_t)index * DISC_D);
    const uint32_t distance = (uint32_t)abs_coord((lv_coord_t)(target - s_pager.x));
    if (distance == 0u)
    {
        pager_apply(target);
        pager_ready(NULL);
        return;
    }
    lv_anim_t a;
    lv_anim_init(&a);
    lv_anim_set_var(&a, &s_pager);
    lv_anim_set_exec_cb(&a, pager_anim_exec);
    lv_anim_set_values(&a, s_pager.x, target);
    const uint32_t ms = distance * 1000u / input_tunables()->slide_settle_px_s;
    lv_anim_set_time(&a, ms == 0u ? 1u : ms);
    lv_anim_set_path_cb(&a, lv_anim_path_ease_out);
    lv_anim_set_ready_cb(&a, pager_ready);
    lv_anim_start(&a);
}

// Follows the finger by `dx`, never past the first or the last page.
static void pager_track(lv_coord_t dx)
{
    const lv_coord_t lo = (lv_coord_t)(-(int32_t)(s_pager.count - 1u) * DISC_D);
    lv_coord_t x = (lv_coord_t)(s_pager.x + dx);
    x = x < lo ? lo : (x > 0 ? 0 : x);
    velocity_sample(&s_pager.vel, x, lv_port_input_time());
    if (x != s_pager.x)
    {
        pager_apply(x);
    }
}

// slide_release's rule for one page's width: a clear movement decides by its direction, a finger
// that stopped by which page is nearer.
static void pager_release(void)
{
    const int32_t v = velocity_px_s(&s_pager.vel); // positive: toward the first page
    const int32_t clear = (int32_t)input_tunables()->slide_fling_px_s / 8;
    const int32_t pos = -(int32_t)s_pager.x;
    int32_t target;
    if (v < -clear)
    {
        target = (pos + DISC_D - 1) / DISC_D;
    }
    else if (v > clear)
    {
        target = pos / DISC_D;
    }
    else
    {
        target = (pos + DISC_D / 2) / DISC_D;
    }
    target = target >= (int32_t)s_pager.count ? (int32_t)s_pager.count - 1 : target;
    pager_go((uint8_t)target);
}

static void pager_clear(void)
{
    lv_anim_del(&s_pager, NULL);
    s_pager.strip = NULL;
    s_page_paging = false;
}

void settings_page_pager_set(lv_obj_t *strip, uint8_t count, uint8_t index, void (*changed)(uint8_t index))
{
    pager_clear();
    s_pager.strip = strip;
    s_pager.count = count;
    s_pager.changed = changed;
    s_pager.index = index;
    pager_apply((lv_coord_t)(-(int32_t)index * DISC_D));
    pager_ready(NULL);
}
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

// Called by a page once it has decided it scrolls and set its offset and range. A page that binds
// its scroll more than once (the benchmark summary, one binding per carousel page) keeps one bar.
static void page_scroll_enable(void)
{
    if (s_page_scrollbar == NULL)
    {
        s_page_scrollbar = scrollbar_create(s_page);
    }
    page_scroll_apply();
}

lv_obj_t *settings_page_disc(void)
{
    return s_page;
}

static kinetic_t s_page_kinetic = {
    .value = &s_page_scroll,
    .max = &s_page_scroll_max,
    .apply = page_scroll_apply,
};

void settings_page_scroll_set(lv_obj_t *obj, lv_coord_t base_y, lv_coord_t max)
{
    settings_page_scroll_bind(obj, base_y, max, 0);
}

void settings_page_scroll_bind(lv_obj_t *obj, lv_coord_t base_y, lv_coord_t max, lv_coord_t offset)
{
    kinetic_stop(&s_page_kinetic);
    s_page_scroll_obj = obj;
    s_page_scroll_base_y = base_y;
    s_page_scroll_max = obj != NULL && max > 0 ? max : 0;
    s_page_scroll = offset < 0 ? 0 : (offset > s_page_scroll_max ? s_page_scroll_max : offset);
    if (obj == NULL)
    {
        if (s_page_scrollbar != NULL)
        {
            lv_obj_add_flag(s_page_scrollbar, LV_OBJ_FLAG_HIDDEN);
        }
        return;
    }
    page_scroll_enable();
}

lv_coord_t settings_page_scroll_offset(void)
{
    return s_page_scroll;
}

static void page_build(page_t kind);

// The touch lock page's switch, tapped through page_event_cb; with the page, below.
static lv_obj_t *s_lock_switch;
static void touch_lock_toggle(void);

// While a page is open, the panel it was opened from is hidden — not merely covered (user,
// 2026-09-28). LVGL v8 skips nothing hidden behind another object on the top layer, so with the
// panel left in place every frame of a page's slide drew the panel and its buttons, then painted
// the page over them: the slowest case the render benchmark's first suite measured. It is the same
// trade the panel already makes with the main screen (main_screen_set_covered): a page appears at
// once, so the panel's disappearing is never seen, and a page swiped away slides off over black;
// the panel returns when the page is gone. Defined with the panel, below.
static bool panel_hide_under_page(void); // true if it hid a visible panel
static void panel_restore_after_page(void);

// A page opened with no panel under it — the benchmark summary — would sit over the live main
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
#ifdef POD_DEV_TOOLS
    pager_clear();
#endif
    lv_obj_del_async(s_page);
    s_page = NULL;
    s_page_slide.obj = NULL;
    s_page_scroll_obj = NULL;
    s_page_scrollbar = NULL;
#ifdef POD_DEV_TOOLS
    // A page opened from the Dev Tools hub goes back to the hub, which kept the panel hidden.
    if (hub_restore())
    {
        return;
    }
#endif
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
    lv_obj_set_user_data(s_page, ring_mask_create(s_page)); // the clean took the old one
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
#ifdef POD_DEV_TOOLS
        s_page_paging = false;
        if (s_pager.strip != NULL)
        {
            // Grabbing a strip still settling stops it where it is.
            lv_anim_del(&s_pager, NULL);
            velocity_reset(&s_pager.vel);
            velocity_sample(&s_pager.vel, s_pager.x, press_time());
        }
#endif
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
#ifdef POD_DEV_TOOLS
        if (s_page_paging)
        {
            pager_track((lv_coord_t)(p.x - s_page_touch.last.x));
            s_page_touch.last = p;
            break;
        }
#endif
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
#ifdef POD_DEV_TOOLS
            if (s_pager.strip != NULL)
            {
                // Sideways on a carousel moves between its pages, for the rest of this press.
                s_page_paging = true;
                pager_track(dx);
                s_page_touch.last = p;
                break;
            }
#endif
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
#ifdef POD_DEV_TOOLS
        else if (s_page_paging)
        {
            pager_track((lv_coord_t)(p.x - s_page_touch.last.x)); // the lift point
            pager_release();
        }
#endif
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
            // The only tappable targets on any page are the language entries, each carrying its
            // stable id, the touch lock's switch, the hub's buttons, each carrying its id, what the
            // dev-tools pages make tappable, the benchmark's start button and the summary's Close.
            const uintptr_t data = (uintptr_t)lv_obj_get_user_data(s_page_touch.target);
            if (s_page_kind == PAGE_LANGUAGE)
            {
                language_select((uint8_t)data);
            }
            else if (s_page_kind == PAGE_TOUCH_LOCK && s_page_touch.target == s_lock_switch)
            {
                touch_lock_toggle();
            }
#ifdef POD_DEV_TOOLS
            else if (s_page_kind == PAGE_DEV_HUB)
            {
                hub_tap(s_page_touch.target);
            }
            else if (s_page_kind >= PAGE_DEV_LINK && s_page_kind <= PAGE_DEV_GESTURES)
            {
                dev_tools_tap(data);
            }
            else if (s_page_kind == PAGE_BENCH_CONFIRM)
            {
                // Asynchronous for page_rebuild_async's reason: it deletes the page this event is
                // still being dispatched on.
                lv_async_call(bench_start_async, NULL);
            }
            else if (s_page_kind == PAGE_BENCH_RESULT && data == DEV_TOOLS_BENCH_CLOSE)
            {
                lv_async_call(bench_result_close_async, NULL);
            }
#endif
        }
        break;

    default:
        break;
    }
}

static void page_open(page_t kind)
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
    if (!panel_hide_under_page())
    {
        // No panel was showing, so the main screen is what this page would slide over.
        s_page_covered_main = true;
        main_screen_set_covered(true);
    }
}


lv_obj_t *settings_page_column(lv_coord_t gap)
{
    lv_obj_t *col = settings_bare_obj(s_page);
    lv_obj_set_size(col, SETTINGS_PAGE_W, LV_SIZE_CONTENT);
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
    lv_obj_t *t = settings_text_label(col, &auris_text_24, AURIS_COLOR_ON_SURFACE);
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
#ifdef POD_DEV_TOOLS
static lv_obj_t *s_display_sliders[3]; // by slider_kind_t, while the Display page is open
#endif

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
    SLIDER_HOLD_VOLUME, // the touch lock page's
    SLIDER_HOLD_MUTE,
} slider_kind_t;

static void touch_lock_page_sync(void); // with the touch lock page, below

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
        case SLIDER_HOLD_VOLUME:
            pod_settings_set_slider_hold_ms(POD_TOUCH_HOLD_STEPS_MS[v]);
            touch_lock_page_sync(); // both at Off turns the lock off, and the switch shows it
            break;
        case SLIDER_HOLD_MUTE:
            pod_settings_set_mute_hold_ms(POD_TOUCH_HOLD_STEPS_MS[v]);
            touch_lock_page_sync();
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
    lv_obj_t *c = settings_text_label(col, &auris_text_18, AURIS_COLOR_CAPTION);
    lv_label_set_text(c, text);
    lv_obj_set_style_pad_top(c, 10, LV_PART_MAIN);
}

static void page_build_display(void)
{
    const pod_settings_values_t *s = pod_settings();
    lv_obj_t *col = settings_page_column(14);

    page_title(col, STR_DISPLAY);

    page_caption(col, tr(STR_BRIGHTNESS));
    lv_obj_t *brightness = page_slider(col, 0, POD_PERCENT_MAX, s->brightness, SLIDER_BRIGHTNESS);

    // All the way right is 100% of the brightness above: idling changes nothing.
    page_caption(col, tr(STR_IDLE_BRIGHTNESS));
    lv_obj_t *dim = page_slider(col, 0, POD_PERCENT_MAX, s->dim_brightness, SLIDER_DIM);

    s_timeout_caption = settings_text_label(col, &auris_text_18, AURIS_COLOR_CAPTION);
    lv_obj_set_style_pad_top(s_timeout_caption, 10, LV_PART_MAIN);
    timeout_caption_update();
    lv_obj_t *timeout =
        page_slider(col, 0, (int32_t)TIMEOUT_STEPS - 1, timeout_step_of(s->idle_dim_timeout_s), SLIDER_TIMEOUT);
#ifdef POD_DEV_TOOLS
    s_display_sliders[SLIDER_BRIGHTNESS] = brightness;
    s_display_sliders[SLIDER_DIM] = dim;
    s_display_sliders[SLIDER_TIMEOUT] = timeout;
#else
    (void)brightness;
    (void)dim;
    (void)timeout;
#endif
}

// --- Touch lock page --------------------------------------------------------------------------
//
// docs/pod/05-touch-interaction.md §5.5. A switch for the lock, then one stepped slider per control
// with its hold time in the caption: Off at the far left, then the steps in pod_settings.h. The
// switch is tapped like a language entry (it bubbles, so a sideways swipe on it still closes the
// page); LVGL's own toggling is off, so the switch only ever shows the setting.

static lv_obj_t *s_lock_captions[2]; // volume, mute
static lv_obj_t *s_lock_sliders[2];

static void lock_button_tint(void); // with the panel, below

static uint8_t hold_step_of(uint16_t ms)
{
    for (uint8_t i = 0; i < POD_TOUCH_HOLD_STEP_COUNT; i++)
    {
        if (POD_TOUCH_HOLD_STEPS_MS[i] == ms)
        {
            return i;
        }
    }
    return 0; // pod_settings snaps every value to a step, so this is not reached
}

// ms below a second, seconds with one decimal from there (user, 2026-12-05).
static void hold_caption_update(lv_obj_t *caption, str_id_t name, uint16_t ms)
{
    if (ms == 0u)
    {
        lv_label_set_text_fmt(caption, "%s  %s", tr(name), tr(STR_OFF));
    }
    else if (ms < 1000u)
    {
        lv_label_set_text_fmt(caption, "%s  %u ms", tr(name), (unsigned)ms);
    }
    else
    {
        lv_label_set_text_fmt(caption, "%s  %u.%u s", tr(name), (unsigned)(ms / 1000u),
                              (unsigned)((ms % 1000u) / 100u));
    }
}

// After any change to the lock: the page (when open), the panel's button and the main screen's
// icon all show what pod_settings now holds — including what its rules changed on their own.
static void touch_lock_page_sync(void)
{
    const pod_settings_values_t *s = pod_settings();
    if (s_page != NULL && s_page_kind == PAGE_TOUCH_LOCK)
    {
        if (s->touch_lock_on != 0u)
        {
            lv_obj_add_state(s_lock_switch, LV_STATE_CHECKED);
        }
        else
        {
            lv_obj_clear_state(s_lock_switch, LV_STATE_CHECKED);
        }
        lv_slider_set_value(s_lock_sliders[0], hold_step_of(s->slider_hold_ms), LV_ANIM_OFF);
        lv_slider_set_value(s_lock_sliders[1], hold_step_of(s->mute_hold_ms), LV_ANIM_OFF);
        hold_caption_update(s_lock_captions[0], STR_LOCK_VOLUME, s->slider_hold_ms);
        hold_caption_update(s_lock_captions[1], STR_LOCK_MUTE, s->mute_hold_ms);
    }
    lock_button_tint();
    main_screen_refresh_touch_lock();
}

static void touch_lock_toggle(void)
{
    pod_settings_set_touch_lock_on(pod_settings()->touch_lock_on == 0u);
    touch_lock_page_sync();
}

static void page_build_touch_lock(void)
{
    const pod_settings_values_t *s = pod_settings();
    lv_obj_t *col = settings_page_column(14);

    page_title(col, STR_TOUCH_LOCK);

    s_lock_switch = lv_switch_create(col);
    lv_obj_remove_style_all(s_lock_switch);
    lv_obj_set_size(s_lock_switch, 80, 40);
    lv_obj_set_style_radius(s_lock_switch, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(s_lock_switch, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(s_lock_switch, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_set_style_radius(s_lock_switch, LV_RADIUS_CIRCLE, LV_PART_INDICATOR);
    lv_obj_set_style_bg_color(s_lock_switch, AURIS_COLOR_ACCENT, LV_PART_INDICATOR | LV_STATE_CHECKED);
    lv_obj_set_style_bg_opa(s_lock_switch, LV_OPA_COVER, LV_PART_INDICATOR | LV_STATE_CHECKED);
    lv_obj_set_style_radius(s_lock_switch, LV_RADIUS_CIRCLE, LV_PART_KNOB);
    lv_obj_set_style_bg_color(s_lock_switch, AURIS_COLOR_ON_SURFACE, LV_PART_KNOB);
    lv_obj_set_style_bg_opa(s_lock_switch, LV_OPA_COVER, LV_PART_KNOB);
    lv_obj_set_style_pad_all(s_lock_switch, -4, LV_PART_KNOB); // a 32 px knob inside the 40 px track
    lv_obj_clear_flag(s_lock_switch, LV_OBJ_FLAG_CHECKABLE);
    lv_obj_add_flag(s_lock_switch, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_set_ext_click_area(s_lock_switch, 18);

    s_lock_captions[0] = settings_text_label(col, &auris_text_18, AURIS_COLOR_CAPTION);
    lv_obj_set_style_pad_top(s_lock_captions[0], 10, LV_PART_MAIN);
    s_lock_sliders[0] = page_slider(col, 0, POD_TOUCH_HOLD_STEP_COUNT - 1, hold_step_of(s->slider_hold_ms),
                                    SLIDER_HOLD_VOLUME);

    s_lock_captions[1] = settings_text_label(col, &auris_text_18, AURIS_COLOR_CAPTION);
    lv_obj_set_style_pad_top(s_lock_captions[1], 10, LV_PART_MAIN);
    s_lock_sliders[1] = page_slider(col, 0, POD_TOUCH_HOLD_STEP_COUNT - 1, hold_step_of(s->mute_hold_ms),
                                    SLIDER_HOLD_MUTE);

    touch_lock_page_sync();
}

// --- Language page ----------------------------------------------------------------------------

#ifdef POD_DEV_TOOLS
static lv_obj_t *s_language_col; // while the Language page is open
#endif

static void page_build_language(void)
{
    lv_obj_t *col = settings_page_column(16);
    page_title(col, STR_LANGUAGE);
#ifdef POD_DEV_TOOLS
    s_language_col = col;
#endif

    for (uint8_t i = 0; i < i18n_language_count(); i++)
    {
        const i18n_language_t *lang = i18n_language_at(i);
        const bool current = (lang->id == i18n_language());

        lv_obj_t *item = settings_bare_obj(col);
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

        lv_obj_t *name = settings_text_label(item, &auris_text_24, AURIS_COLOR_ON_SURFACE);
        lv_label_set_text(name, lang->name);
        lv_obj_center(name);
    }
}

// --- Info page --------------------------------------------------------------------------------

static void info_row(lv_obj_t *col, str_id_t caption, const char *value)
{
    lv_obj_t *c = settings_text_label(col, &auris_text_18, AURIS_COLOR_CAPTION);
    lv_label_set_text(c, tr(caption));
    lv_obj_t *v = settings_text_label(col, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(v, value);
    lv_obj_set_style_pad_bottom(v, 6, LV_PART_MAIN);
}

static void page_build_info(void)
{
    lv_obj_t *col = settings_page_column(2);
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
}

#ifdef POD_DEV_TOOLS
// A settings_page_column page taller than the screen scrolls, through page_event_cb's vertical
// drag. Its window is the middle 380 px of the disc, where the circle is still wide enough for the
// column.
#define PAGE_VIEW_H 380
#define PAGE_SCROLL_EXTRA 60

void settings_page_scroll_if_tall(lv_obj_t *col)
{
    lv_obj_update_layout(col);
    const lv_coord_t h = lv_obj_get_height(col);
    if (h <= PAGE_VIEW_H)
    {
        return;
    }
    // Centred, a column of height h reaches h/2 either side of the middle; this offset puts its top
    // at the window's top instead, and scrolling moves it up from there. A little past the end, so
    // the last card can be brought up towards the middle, where the circle is widest, rather than
    // stopping at the window's bottom edge (user, 2026-09-28).
    settings_page_scroll_set(col, (lv_coord_t)(h / 2 - PAGE_VIEW_H / 2), (lv_coord_t)(h - PAGE_VIEW_H + PAGE_SCROLL_EXTRA));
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
    case PAGE_TOUCH_LOCK:
        page_build_touch_lock();
        break;
#ifdef POD_DEV_TOOLS
    case PAGE_DEV_HUB:
        hub_build();
        break;
    case PAGE_DEV_LINK:
        dev_tools_build(DEV_PAGE_LINK);
        break;
    case PAGE_DEV_INPUT:
        dev_tools_build(DEV_PAGE_INPUT);
        break;
    case PAGE_DEV_DRAW:
        dev_tools_build(DEV_PAGE_DRAW);
        break;
    case PAGE_DEV_SYSTEM:
        dev_tools_build(DEV_PAGE_SYSTEM);
        break;
    case PAGE_DEV_GESTURES:
        dev_tools_build(DEV_PAGE_GESTURES);
        break;
    case PAGE_BENCH_CONFIRM:
        dev_tools_build_bench_confirm();
        break;
    case PAGE_BENCH_RESULT:
        dev_tools_build_bench_result();
        break;
#endif
    }
}

// ---------------------------------------------------------------------------------------------
// The panel
// ---------------------------------------------------------------------------------------------

// A button in a grid. `icon` NULL: a developer tool with no glyph of its own, labelled with `text`
// in the monospace font instead. `id` is what a tap on it reports, in the button's user data.
typedef struct
{
    const char *icon;
    const char *text;
    uint8_t id;
} button_def_t;

// The most buttons a grid holds today: the hub's nine (3 + 3 + 3, which scrolls a little) while the
// temporary Gestures page is there (GESTURE PROBE, docs/pod/08-open-product-decisions.md §8); eight
// again once it goes.
#ifdef POD_DEV_TOOLS
#define GRID_MAX_BUTTONS 9
#else
#define GRID_MAX_BUTTONS 8
#endif

// Round buttons in rows of up to three, with a status line under them: the panel's layout, which
// the Dev Tools hub shares. The rows scroll, in `content`; the status stays where it is, and a fade
// above it (grid_fade_draw) takes away whatever row scrolls down toward it (user, 2026-10-11).
typedef struct
{
    lv_obj_t *content;
    lv_obj_t *fade;  // the strip above the status
    lv_obj_t *cover; // from the status down, in the disc's colour
    lv_obj_t *rows[GRID_MAX_BUTTONS]; // one flex row per line of buttons, top first
    lv_obj_t *glyphs[GRID_MAX_BUTTONS]; // each button's label, in display order
    uint8_t row_count;
    uint8_t buttons_per_row;
    uint8_t top_row_buttons;
    lv_obj_t *status_label;
    lv_obj_t *status_icon;
    uint8_t status_lines;
} grid_t;

static bool grid_shows(const grid_t *g, lv_obj_t *button); // with the grid, below

static slide_t s_panel_slide;
static lv_obj_t *s_panel;
static grid_t s_grid;
static lv_obj_t *s_scrollbar;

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

// In display order: a button's id is also its index in the grid (settings_panel_bench_point,
// lock_button_tint).
typedef enum
{
    BUTTON_DISPLAY = 0,
    BUTTON_TOUCH_LOCK,
    BUTTON_ROTATE,
    BUTTON_LANGUAGE,
    BUTTON_INFO,
#ifdef POD_DEV_TOOLS
    BUTTON_DEV,
#endif
} button_t;

// The buttons in display order. The developer tools are one button, the hub, so a dev build's panel
// is laid out as a release build's is.
static const button_def_t s_buttons[] = {
    {AURIS_ICON_DISPLAY, NULL, BUTTON_DISPLAY},
    {AURIS_ICON_TOUCH_LOCK, NULL, BUTTON_TOUCH_LOCK},
    {AURIS_ICON_ROTATE, NULL, BUTTON_ROTATE},
    {AURIS_ICON_LANGUAGE, NULL, BUTTON_LANGUAGE},
    {AURIS_ICON_INFO, NULL, BUTTON_INFO},
#ifdef POD_DEV_TOOLS
    {AURIS_ICON_DEV_TOOLS, NULL, BUTTON_DEV},
#endif
};
#define BUTTON_COUNT (sizeof(s_buttons) / sizeof(s_buttons[0]))
_Static_assert(BUTTON_COUNT <= GRID_MAX_BUTTONS, "the panel's buttons fit a grid");

static void scroll_apply(void)
{
    lv_obj_set_y(s_grid.content, (lv_coord_t)(s_content_base_y + s_scroll));

    // s_scroll counts up from the list's bottom end; the scrollbar counts from its top.
    scrollbar_update(s_scrollbar, (lv_coord_t)(s_scroll_max - s_scroll), s_scroll_max,
                     lv_obj_get_height(s_grid.content));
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

// Places the rows inside the scrolling content and the fixed status under them, and works out how
// far the rows scroll. Everything is anchored at the bottom (user, 2026-09-28): the status sits
// exactly where the main screen's name does, a second line of it pushing the first up as there.
// The rows sit above it: centred on the circle when they fit, stacked up from the status when they
// scroll (below), the bottom row then resting one gap above it — clear of the fade, which fills that
// gap — and leaving through the fade as the list scrolls toward its first rows.
//
// There is no clipping window: the content is a child of the disc, so the round glass itself cuts
// whatever lies past the edge. A list scrolls only when its top row, at rest, would sit further up
// than that row's reach (row_reach); scrolling to the other end brings it down exactly that far.
//
// Coordinates below are relative to the disc's centre, in the rest position. Returns where the
// content sits at the bottom end of its scroll (`base_y`, from the disc's top) and how far it
// scrolls (`scroll_max`, 0 when it fits).
static void grid_layout(grid_t *g, lv_coord_t *base_y, lv_coord_t *scroll_max)
{
    const bool icon = !lv_obj_has_flag(g->status_icon, LV_OBJ_FLAG_HIDDEN);
    lv_coord_t status_top;
    if (icon)
    {
        status_top = (lv_coord_t)(STATUS_Y - lv_font_get_line_height(&auris_icons_48) / 2);
    }
    else
    {
        // settings_panel_set_status's alignment, expressed as its top edge.
        const lv_coord_t line_h = lv_font_get_line_height(&auris_text_24);
        const lv_coord_t h = (lv_coord_t)(g->status_lines * line_h);
        const lv_coord_t centre = (lv_coord_t)(STATUS_Y - ((g->status_lines - 1) * line_h) / 2);
        status_top = (lv_coord_t)(centre - h / 2);
    }

    // The lowest the bottom row may sit: one gap above the status. A list that scrolls rests there.
    const lv_coord_t lowest_y = (lv_coord_t)(status_top - BUTTON_GAP - BUTTON_D / 2);
    const lv_coord_t rise = (lv_coord_t)((g->row_count - 1) * BUTTON_PITCH);
    const lv_coord_t reach = row_reach(g->top_row_buttons);

    // A list that fits is instead centred on its full rows — every row but a shorter top one — so
    // the widest part of the layout sits across the widest part of the circle (user, 2026-09-28):
    // 2 + 3 puts the three on the centre line, 2 + 2 straddles it. Never lower than the status
    // allows; if that leaves the top row past its reach, the list scrolls and rests at the bottom.
    const uint8_t full_rows = (uint8_t)(g->top_row_buttons < g->buttons_per_row ? g->row_count - 1u : g->row_count);
    lv_coord_t bottom_row_y = (lv_coord_t)((full_rows - 1) * BUTTON_PITCH / 2);
    if (bottom_row_y > lowest_y || bottom_row_y - rise < -reach)
    {
        bottom_row_y = lowest_y;
    }
    const lv_coord_t top_row_y = (lv_coord_t)(bottom_row_y - rise);
    const lv_coord_t content_top = (lv_coord_t)(top_row_y - BUTTON_D / 2);

    lv_obj_set_height(g->content, (lv_coord_t)(bottom_row_y + BUTTON_D / 2 - content_top));
    for (uint8_t i = 0; i < g->row_count; i++)
    {
        const lv_coord_t y = (lv_coord_t)(top_row_y + i * BUTTON_PITCH - BUTTON_D / 2);
        lv_obj_align(g->rows[i], LV_ALIGN_TOP_MID, 0, (lv_coord_t)(y - content_top));
    }
    lv_obj_align(g->status_label, LV_ALIGN_TOP_MID, 0, (lv_coord_t)(DISC_D / 2 + status_top));
    lv_obj_align(g->status_icon, LV_ALIGN_TOP_MID, 0, (lv_coord_t)(DISC_D / 2 + status_top));

    // The fade: from one gap above the status — the lowest a row ever rests — to the disc's bottom.
    const lv_coord_t fade_top = (lv_coord_t)(DISC_D / 2 + status_top - BUTTON_GAP);
    lv_obj_set_pos(g->fade, 0, fade_top);
    lv_obj_set_size(g->fade, DISC_D, BUTTON_GAP);
    lv_obj_set_pos(g->cover, 0, (lv_coord_t)(fade_top + BUTTON_GAP));
    lv_obj_set_size(g->cover, DISC_D, (lv_coord_t)(DISC_D - fade_top - BUTTON_GAP));

    *scroll_max = top_row_y < -reach ? (lv_coord_t)(-reach - top_row_y) : 0;
    *base_y = (lv_coord_t)(DISC_D / 2 + content_top);

    // The scrollbar sizes its thumb from the content's height, which LVGL only computes at its next
    // layout pass: without this, a grid that opens scrolled showed no scrollbar until the first drag.
    lv_obj_update_layout(g->content);
}

static void panel_layout(void)
{
    grid_layout(&s_grid, &s_content_base_y, &s_scroll_max);
    if (s_scroll > s_scroll_max)
    {
        s_scroll = s_scroll_max;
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
#ifdef POD_DEV_TOOLS
    // Not for the benchmark's scripted panel, which puts every setting back when it ends: a flash
    // write mid-run would park this core inside a measured scenario (docs/pod/03-multicore.md §3.4).
    if (render_bench_running())
    {
        return;
    }
#endif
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
    case BUTTON_TOUCH_LOCK:
        // A tap toggles; a hold opens the page (panel_event_cb, lock_hold_*).
        touch_lock_toggle();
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
    case BUTTON_DEV:
        page_open(PAGE_DEV_HUB);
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

// The touch lock button: a tap toggles the lock, a hold opens its page (user, 2026-12-05). While
// held the button shrinks a little, over the hold; reaching its end opens the page, and the finger
// then presses nothing until it is lifted. The shrink is a transform, which draws the circle smaller
// without moving the row's other buttons.
#define LOCK_HOLD_MS LV_INDEV_DEF_LONG_PRESS_TIME // LVGL's own long-press default (400 ms), which the user kept
#define LOCK_HOLD_SHRINK_PX 6  // per side: 104 px to 92 px

static bool s_lock_holding;

static lv_obj_t *panel_button(button_t which)
{
    return lv_obj_get_parent(s_grid.glyphs[which]);
}

// Neutral when off, the accent when on — the one panel button with a state of its own.
static void lock_button_tint(void)
{
    if (s_panel == NULL)
    {
        return;
    }
    lv_obj_t *b = panel_button(BUTTON_TOUCH_LOCK);
    const bool on = pod_settings()->touch_lock_on != 0u;
    lv_obj_set_style_bg_color(b, on ? AURIS_COLOR_ACCENT : AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, on ? AURIS_COLOR_ACCENT_PRESSED : AURIS_COLOR_PANEL_BUTTON_PRESSED,
                              LV_STATE_PRESSED);
}

static void lock_shrink_anim(void *obj, int32_t value)
{
    lv_obj_set_style_transform_width((lv_obj_t *)obj, (lv_coord_t)-value, LV_PART_MAIN);
    lv_obj_set_style_transform_height((lv_obj_t *)obj, (lv_coord_t)-value, LV_PART_MAIN);
}

static void lock_hold_stop(void)
{
    if (!s_lock_holding)
    {
        return;
    }
    s_lock_holding = false;
    lv_obj_t *b = panel_button(BUTTON_TOUCH_LOCK);
    lv_anim_del(b, lock_shrink_anim);
    lock_shrink_anim(b, 0);
}

static void lock_hold_done(lv_anim_t *finished)
{
    (void)finished;
    lock_hold_stop();
    lv_port_end_press();
    page_open(PAGE_TOUCH_LOCK);
}

static void lock_hold_start(void)
{
    s_lock_holding = true;
    lv_anim_t a;
    lv_anim_init(&a);
    lv_anim_set_var(&a, panel_button(BUTTON_TOUCH_LOCK));
    lv_anim_set_exec_cb(&a, lock_shrink_anim);
    lv_anim_set_values(&a, 0, LOCK_HOLD_SHRINK_PX);
    lv_anim_set_time(&a, LOCK_HOLD_MS);
    lv_anim_set_path_cb(&a, lv_anim_path_ease_out);
    lv_anim_set_ready_cb(&a, lock_hold_done);
    lv_anim_start(&a);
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
        lock_hold_stop();
        if (s_panel_touch.target == panel_button(BUTTON_TOUCH_LOCK) && s_panel_slide.pos == 0 &&
            grid_shows(&s_grid, s_panel_touch.target))
        {
            lock_hold_start();
        }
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
        lock_hold_stop(); // a drag that started on the button is the list's or the panel's
        apply_panel_step((lv_coord_t)(p.y - s_panel_touch.last.y));
        s_panel_touch.last = p;
        break;

    case LV_EVENT_RELEASED:
    case LV_EVENT_PRESS_LOST:
        lock_hold_stop(); // let go before the hold's end: a tap, handled below like any other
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
        else if (code == LV_EVENT_RELEASED && !s_panel_touch.moved && s_panel_touch.target != s_panel &&
                 grid_shows(&s_grid, s_panel_touch.target))
        {
            button_activate((button_t)(uintptr_t)lv_obj_get_user_data(s_panel_touch.target));
        }
        break;

    default:
        break;
    }
}

static lv_obj_t *grid_button(lv_obj_t *row, const button_def_t *def)
{
    lv_obj_t *b = settings_bare_obj(row);
    lv_obj_set_size(b, BUTTON_D, BUTTON_D);
    lv_obj_set_style_radius(b, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON_PRESSED, LV_STATE_PRESSED);
    lv_obj_set_style_bg_opa(b, LV_OPA_COVER, LV_PART_MAIN);
    // Bubbling hands every press to the disc's own handler, which is what lets a drag that starts on
    // a button still scroll the list or close the disc.
    lv_obj_add_flag(b, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_set_user_data(b, (void *)(uintptr_t)def->id);

    lv_obj_t *glyph =
        settings_text_label(b, def->icon != NULL ? &auris_icons_48 : &lv_font_unscii_16, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(glyph, def->icon != NULL ? def->icon : def->text);
    lv_obj_center(glyph);
    return glyph;
}

// A 4×4 ordered-dither matrix, as rounding offsets 0..255. lv_color_mix steps the mix in 32 levels
// and RGB565 has only ~20 red and blue steps between a button and the disc, so a blended row came out
// as visible bands, green stepping at other rows than red and blue (hardware, 2026-10-11). Mixing at
// 8-bit precision and rounding each pixel by its place in the matrix spreads the in-between shades
// over neighbouring pixels instead.
static const uint8_t s_bayer4[4][4] = {
    {8, 136, 40, 168},
    {200, 72, 232, 104},
    {56, 184, 24, 152},
    {248, 120, 216, 88},
};

// `fg` over `bg` at `cover`/255, each channel rounded by `dither`.
static lv_color_t fade_mix(lv_color_t fg, lv_color_t bg, uint32_t cover, uint32_t dither)
{
    const uint32_t keep = 255u - cover;
    lv_color_t out;
    LV_COLOR_SET_R(out, (LV_COLOR_GET_R(fg) * cover + LV_COLOR_GET_R(bg) * keep + dither) / 255u);
    LV_COLOR_SET_G(out, (LV_COLOR_GET_G(fg) * cover + LV_COLOR_GET_G(bg) * keep + dither) / 255u);
    LV_COLOR_SET_B(out, (LV_COLOR_GET_B(fg) * cover + LV_COLOR_GET_B(bg) * keep + dither) / 255u);
    return out;
}
// The fade over the rows, above the status: transparent at its top, the disc's own colour by the
// status's top edge, where the cover takes over, so a row scrolling toward the status thins out over the
// gap and is gone before it reaches it. Drawn straight into the band, like the ring mask, rather
// than by fading each button, which would blend every pixel of every button on its way down.
static void grid_fade_draw(lv_event_t *e)
{
    lv_obj_t *f = lv_event_get_target(e);
    lv_draw_ctx_t *ctx = lv_event_get_draw_ctx(e);
    lv_area_t box;
    lv_obj_get_coords(f, &box);
    lv_area_t a;
    if (!_lv_area_intersect(&a, ctx->clip_area, &box))
    {
        return;
    }
#ifdef POD_DEV_TOOLS
    const uint32_t t0 = lv_port_draw_custom_begin(); // the draw profile's Minor row, with the ring
#endif
    const lv_color_t color = AURIS_COLOR_PANEL;
    const lv_coord_t stride = lv_area_get_width(ctx->buf_area);
    for (lv_coord_t y = a.y1; y <= a.y2; y++)
    {
        // Through lv_color_t: ctx->buf is void *, which GCC steps in bytes, not pixels.
        lv_color_t *row = (lv_color_t *)ctx->buf + (int32_t)(y - ctx->buf_area->y1) * stride - ctx->buf_area->x1;
        // 0 on the strip's first row, where the bottom row rests, nearly full on its last.
        const uint32_t cover = (uint32_t)(y - box.y1) * 255u / BUTTON_GAP;
        const uint8_t *bayer = s_bayer4[y & 3];
        for (lv_coord_t x = a.x1; x <= a.x2; x++)
        {
            row[x] = fade_mix(color, row[x], cover, bayer[x & 3]);
        }
    }
#ifdef POD_DEV_TOOLS
    lv_port_draw_custom_end(t0);
#endif
}

// Whether a tapped button is in view: one more than half under the fade cannot be seen well enough
// to be meant, so a tap on it does nothing.
static bool grid_shows(const grid_t *g, lv_obj_t *button)
{
    lv_area_t b;
    lv_area_t f;
    lv_obj_get_coords(button, &b);
    lv_obj_get_coords(g->fade, &f);
    return (b.y1 + b.y2) / 2 < f.y1;
}

// Builds `count` buttons and an empty status line on `disc`; grid_layout places them.
static void grid_create(grid_t *g, lv_obj_t *disc, const button_def_t *defs, uint8_t count)
{
    // The button rows, which scroll. Full disc width, so rows centre on the disc; its height and
    // position are grid_layout's.
    g->content = settings_bare_obj(disc);
    lv_obj_set_width(g->content, DISC_D);
    lv_obj_add_flag(g->content, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(g->content, LV_OBJ_FLAG_CLICKABLE);

    // As few rows as three to a row allows, the buttons spread as evenly as they go: 4 is 2 + 2,
    // 5 is 2 + 3, 7 is 1 + 3 + 3. What does not divide evenly makes the TOP row shorter, where the
    // circle is narrowest (user, 2026-09-28).
    g->row_count = (uint8_t)((count + MAX_COLUMNS - 1u) / MAX_COLUMNS);
    const uint8_t columns = (uint8_t)((count + g->row_count - 1u) / g->row_count);
    g->buttons_per_row = columns;
    g->top_row_buttons = (uint8_t)(count - (g->row_count - 1u) * columns);

    uint8_t next = 0;
    for (uint8_t r = 0; r < g->row_count; r++)
    {
        lv_obj_t *row = settings_bare_obj(g->content);
        lv_obj_set_size(row, LV_SIZE_CONTENT, BUTTON_D);
        lv_obj_set_flex_flow(row, LV_FLEX_FLOW_ROW);
        lv_obj_set_style_pad_column(row, BUTTON_GAP, LV_PART_MAIN);
        lv_obj_add_flag(row, LV_OBJ_FLAG_EVENT_BUBBLE);
        lv_obj_clear_flag(row, LV_OBJ_FLAG_CLICKABLE);
        g->rows[r] = row;

        const uint8_t in_row = r == 0u ? g->top_row_buttons : columns;
        for (uint8_t i = 0; i < in_row; i++, next++)
        {
            g->glyphs[next] = grid_button(row, &defs[next]);
        }
    }

    // Over the rows and under the status, which stays on the disc itself.
    g->fade = settings_bare_obj(disc);
    lv_obj_clear_flag(g->fade, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_add_event_cb(g->fade, grid_fade_draw, LV_EVENT_DRAW_MAIN, NULL);

    // Under the status: a plain background, so a row scrolled that far is simply covered.
    g->cover = settings_bare_obj(disc);
    lv_obj_clear_flag(g->cover, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_set_style_bg_color(g->cover, AURIS_COLOR_PANEL, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(g->cover, LV_OPA_COVER, LV_PART_MAIN);

    g->status_label = settings_text_label(disc, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_obj_set_width(g->status_label, STATUS_W);
    lv_label_set_long_mode(g->status_label, LV_LABEL_LONG_WRAP);
    lv_label_set_text(g->status_label, "");
    g->status_lines = 1;

    g->status_icon = settings_text_label(disc, &auris_icons_48, AURIS_STATUS_NEUTRAL);
    lv_obj_add_flag(g->status_icon, LV_OBJ_FLAG_HIDDEN);
}

void settings_panel_init(void)
{
    // The discs move partly off screen, which would otherwise make LVGL's top layer scrollable
    // and let a drag scroll it (see disc_create).
    lv_obj_clear_flag(lv_layer_top(), LV_OBJ_FLAG_SCROLLABLE);

    s_panel = disc_create();
    lv_obj_add_event_cb(s_panel, panel_event_cb, LV_EVENT_ALL, NULL);
    grid_create(&s_grid, s_panel, s_buttons, (uint8_t)BUTTON_COUNT);
    lock_button_tint();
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
    // The lock can change outside the panel (the render benchmark sets it), so its button is
    // brought up to date each time the panel comes out.
    lock_button_tint();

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
            lv_obj_set_style_text_color(s_grid.status_icon, color, LV_PART_MAIN);
        }
        return;
    }
    s_status_valid = true;
    s_shown_icon = icon;

    if (icon != NULL)
    {
        lv_label_set_text(s_grid.status_icon, icon);
        lv_obj_set_style_text_color(s_grid.status_icon, color, LV_PART_MAIN);
        lv_obj_clear_flag(s_grid.status_icon, LV_OBJ_FLAG_HIDDEN);
        lv_obj_add_flag(s_grid.status_label, LV_OBJ_FLAG_HIDDEN);
        panel_layout();
        return;
    }

    strncpy(s_shown_alias, alias, sizeof(s_shown_alias) - 1);
    s_shown_alias[sizeof(s_shown_alias) - 1] = '\0';

    // Same layout rule as the main screen's name: one line where it always sits, two lines grow
    // upward (docs/pod/04-display-rendering.md §4.5) — and push the buttons up with them (panel_layout).
    char wrapped[TEXT_WRAP_MAX_OUT];
    s_grid.status_lines = text_wrap_two_lines(s_shown_alias, &auris_text_24, STATUS_W, wrapped);
    lv_label_set_text(s_grid.status_label, wrapped);

    lv_obj_add_flag(s_grid.status_icon, LV_OBJ_FLAG_HIDDEN);
    lv_obj_clear_flag(s_grid.status_label, LV_OBJ_FLAG_HIDDEN);
    panel_layout();
}

#ifdef POD_DEV_TOOLS
static void hub_drop(void);
#endif

// The page, and the hub under it if there is one, go at once.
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
#ifdef POD_DEV_TOOLS
        pager_clear();
        hub_drop();
#endif
        page_uncover_main();
        panel_restore_after_page();
    }
}

// Every page closed and the panel hidden, at once, with no slide.
static void panel_drop(void)
{
    // A hold on the lock button gets no release when the press is cancelled (a transfer), so its
    // animation is stopped here, or it would open the page over whatever took the panel away.
    lock_hold_stop();
    page_drop();
    lv_anim_del(&s_panel_slide, slide_anim_exec);
    kinetic_stop(&s_panel_kinetic);
    s_scroll = 0;
    scroll_apply();
    slide_apply(&s_panel_slide, s_panel_slide.hidden);
    lv_obj_add_flag(s_panel, LV_OBJ_FLAG_HIDDEN);
}

void settings_panel_dismiss(void)
{
    if (s_page == NULL && lv_obj_has_flag(s_panel, LV_OBJ_FLAG_HIDDEN) && s_panel_slide.pos == s_panel_slide.hidden)
    {
        return;
    }
    panel_drop();
#ifdef POD_DEV_TOOLS
    // As in panel_settled: no flash write inside a measured benchmark scenario.
    if (render_bench_running())
    {
        return;
    }
#endif
    // The panel closed, so whatever was changed in it is final: the same moment panel_settled names.
    pod_settings_request_commit();
}

#ifdef POD_DEV_TOOLS
// ---------------------------------------------------------------------------------------------
// The Dev Tools hub (docs/pod/04-display-rendering.md §4.9)
//
// A page laid out as the panel is — the same grid of round buttons, "Dev Tools" where the panel shows
// its status — opening one developer page each, and carrying the recording controls for all of them.
// English only and in the monospace font, like every developer tool.
//
// The pages it opens are ordinary pages one level down: opening one hides the hub, as a page hides
// the panel, and swiping it away brings the hub back. One level is all there is, so the hub kept
// underneath is a single disc and its slide, swapped back into the page's place when the page above
// it has gone (hub_restore). Hidden, it costs nothing to draw.
// ---------------------------------------------------------------------------------------------

typedef enum
{
    HUB_NONE = 0, // what a tap on anything but a button carries
    HUB_BENCH,
    HUB_LINK,
    HUB_INPUT,
    HUB_DRAW,
    HUB_SYSTEM,
    HUB_GESTURES, // GESTURE PROBE (temporary)
    HUB_RECORD,
    HUB_FREEZE,
    HUB_RESET,
} hub_button_t;

// 3 + 3 + 3: the pages above, the controls together on the bottom row, next to the title. GESTURE is
// the temporary probe page (docs/pod/08-open-product-decisions.md §8); without it this is 2 + 3 + 3.
static const button_def_t s_hub_buttons[] = {
    {NULL, "BENCH", HUB_BENCH},   {NULL, "LINK", HUB_LINK},     {NULL, "INPUT", HUB_INPUT},
    {NULL, "DRAW", HUB_DRAW},     {NULL, "SYSTEM", HUB_SYSTEM}, {NULL, "GESTURE", HUB_GESTURES},
    {NULL, "", HUB_RECORD},       {NULL, "", HUB_FREEZE},       {NULL, "RESET", HUB_RESET},
};
#define HUB_BUTTON_COUNT (sizeof(s_hub_buttons) / sizeof(s_hub_buttons[0]))
_Static_assert(HUB_BUTTON_COUNT <= GRID_MAX_BUTTONS, "the hub's buttons fit a grid");
#define HUB_RECORD_INDEX 6u // s_hub_buttons' Start/Stop
#define HUB_FREEZE_INDEX 7u // and Freeze/Live

// The hub while a page is open over it; NULL otherwise. Its scroll is kept with it, since the page
// above uses the same scroll state.
static lv_obj_t *s_hub;
static slide_t s_hub_slide;
static struct
{
    lv_obj_t *obj;
    lv_obj_t *bar;
    lv_coord_t offset;
    lv_coord_t max;
    lv_coord_t base_y;
} s_hub_scroll;
static lv_obj_t *s_hub_record_glyph;
static lv_obj_t *s_hub_freeze_glyph;

// The hub's own grid, for its layout and to tell a tap on a faded button.
static grid_t s_hub_grid;

// Each control names what a tap would do.
static void hub_refresh(void)
{
    lv_label_set_text(s_hub_record_glyph, dev_tools_recording() ? "STOP" : "START");
    lv_label_set_text(s_hub_freeze_glyph, dev_tools_frozen() ? "LIVE" : "FREEZE");
}

static void hub_build(void)
{
    grid_t *g = &s_hub_grid;
    grid_create(g, s_page, s_hub_buttons, (uint8_t)HUB_BUTTON_COUNT);
    lv_label_set_text(g->status_label, "Dev Tools");
    lv_coord_t base_y;
    lv_coord_t scroll_max;
    grid_layout(g, &base_y, &scroll_max);
    s_hub_record_glyph = g->glyphs[HUB_RECORD_INDEX];
    s_hub_freeze_glyph = g->glyphs[HUB_FREEZE_INDEX];
    hub_refresh();

    // Eight buttons reach a little past the top row's reach, so the hub scrolls, through the page's
    // own vertical drag. It opens at the bottom end, title and controls in view, as the panel does;
    // the page's offset counts down from the top end, which sits scroll_max lower.
    lv_obj_set_y(g->content, base_y);
    if (scroll_max > 0)
    {
        settings_page_scroll_set(g->content, (lv_coord_t)(base_y + scroll_max), scroll_max);
        s_page_scroll = scroll_max;
        page_scroll_apply();
    }
}
static void hub_open(page_t kind)
{
    lv_anim_del(&s_page_slide, slide_anim_exec);
    kinetic_stop(&s_page_kinetic);
    s_hub = s_page;
    s_hub_slide = s_page_slide;
    s_hub_scroll.obj = s_page_scroll_obj;
    s_hub_scroll.bar = s_page_scrollbar;
    s_hub_scroll.offset = s_page_scroll;
    s_hub_scroll.max = s_page_scroll_max;
    s_hub_scroll.base_y = s_page_scroll_base_y;
    lv_obj_add_flag(s_hub, LV_OBJ_FLAG_HIDDEN);
    s_page = NULL;
    page_open(kind); // the panel stays hidden: the hub hid it
}

static void hub_tap(lv_obj_t *target)
{
    if (!grid_shows(&s_hub_grid, target))
    {
        return;
    }
    switch ((hub_button_t)(uintptr_t)lv_obj_get_user_data(target))
    {
    case HUB_BENCH:
        hub_open(PAGE_BENCH_CONFIRM);
        break;
    case HUB_LINK:
        hub_open(PAGE_DEV_LINK);
        break;
    case HUB_INPUT:
        hub_open(PAGE_DEV_INPUT);
        break;
    case HUB_DRAW:
        hub_open(PAGE_DEV_DRAW);
        break;
    case HUB_SYSTEM:
        hub_open(PAGE_DEV_SYSTEM);
        break;
    case HUB_GESTURES:
        hub_open(PAGE_DEV_GESTURES);
        break;
    case HUB_RECORD:
        dev_tools_toggle_recording();
        hub_refresh();
        break;
    case HUB_FREEZE:
        dev_tools_toggle_freeze();
        hub_refresh();
        break;
    case HUB_RESET:
        dev_tools_reset();
        break;
    case HUB_NONE:
    default:
        break;
    }
}

// The page over the hub has gone: the hub takes its place again. False if there was no hub under it.
static bool hub_restore(void)
{
    if (s_hub == NULL)
    {
        return false;
    }
    s_page = s_hub;
    s_page_slide = s_hub_slide;
    s_page_kind = PAGE_DEV_HUB;
    s_hub = NULL;
    s_page_scroll_obj = s_hub_scroll.obj;
    s_page_scrollbar = s_hub_scroll.bar;
    s_page_scroll = s_hub_scroll.offset;
    s_page_scroll_max = s_hub_scroll.max;
    s_page_scroll_base_y = s_hub_scroll.base_y;
    lv_obj_clear_flag(s_page, LV_OBJ_FLAG_HIDDEN);
    hub_refresh();
    return true;
}

static void hub_drop(void)
{
    if (s_hub != NULL)
    {
        lv_obj_del(s_hub);
        s_hub = NULL;
    }
}

// ---------------------------------------------------------------------------------------------
// Render benchmark hooks
// ---------------------------------------------------------------------------------------------

// Confirming starts every run from the same place: the page and the panel go away at once, and
// the benchmark takes over the bare main screen (user's spec).
static void bench_start_async(void *unused)
{
    (void)unused;
    settings_panel_bench_reset();
    render_bench_start();
}

void settings_panel_bench_reset(void)
{
    panel_drop();
}

bool settings_panel_bench_closed(void)
{
    return s_page == NULL && s_hub == NULL && lv_obj_has_flag(s_panel, LV_OBJ_FLAG_HIDDEN);
}

// The middle of a grid button with user data `id`, if the grid shows it.
static bool grid_point(const grid_t *g, uint8_t count, uint8_t id, lv_point_t *out)
{
    for (uint8_t i = 0; i < count; i++)
    {
        lv_obj_t *button = lv_obj_get_parent(g->glyphs[i]);
        if ((uintptr_t)lv_obj_get_user_data(button) != id)
        {
            continue;
        }
        if (!grid_shows(g, button))
        {
            return false;
        }
        lv_area_t c;
        lv_obj_get_coords(button, &c);
        out->x = (lv_coord_t)((c.x1 + c.x2) / 2);
        out->y = (lv_coord_t)((c.y1 + c.y2) / 2);
        return true;
    }
    return false;
}

static bool obj_point(lv_obj_t *obj, lv_point_t *out)
{
    lv_area_t c;
    lv_obj_get_coords(obj, &c);
    out->x = (lv_coord_t)((c.x1 + c.x2) / 2);
    out->y = (lv_coord_t)((c.y1 + c.y2) / 2);
    return true;
}

bool settings_panel_bench_point(settings_bench_target_t target, uint8_t pct, lv_point_t *out)
{
    // Positions come from the last layout; one pass first, for a page built this very step.
    lv_obj_update_layout(lv_layer_top());

    switch (target)
    {
    case SETTINGS_BENCH_DISPLAY:
    case SETTINGS_BENCH_ROTATE:
    case SETTINGS_BENCH_LANGUAGE:
    case SETTINGS_BENCH_INFO:
    case SETTINGS_BENCH_DEV:
    {
        static const button_t buttons[] = {BUTTON_DISPLAY, BUTTON_ROTATE, BUTTON_LANGUAGE, BUTTON_INFO, BUTTON_DEV};
        if (lv_obj_has_flag(s_panel, LV_OBJ_FLAG_HIDDEN) || s_page != NULL)
        {
            return false;
        }
        return grid_point(&s_grid, (uint8_t)BUTTON_COUNT, (uint8_t)buttons[target - SETTINGS_BENCH_DISPLAY], out);
    }

    case SETTINGS_BENCH_HUB_LINK:
    case SETTINGS_BENCH_HUB_INPUT:
    case SETTINGS_BENCH_HUB_DRAW:
    case SETTINGS_BENCH_HUB_SYSTEM:
    case SETTINGS_BENCH_HUB_RECORD:
    case SETTINGS_BENCH_HUB_FREEZE:
    {
        static const hub_button_t buttons[] = {HUB_LINK, HUB_INPUT, HUB_DRAW, HUB_SYSTEM, HUB_RECORD, HUB_FREEZE};
        if (s_page == NULL || s_page_kind != PAGE_DEV_HUB)
        {
            return false;
        }
        return grid_point(&s_hub_grid, (uint8_t)HUB_BUTTON_COUNT,
                          (uint8_t)buttons[target - SETTINGS_BENCH_HUB_LINK], out);
    }

    case SETTINGS_BENCH_LANGUAGE_CURRENT:
    case SETTINGS_BENCH_LANGUAGE_OTHER:
    {
        if (s_page == NULL || s_page_kind != PAGE_LANGUAGE)
        {
            return false;
        }
        // The entries are the column's clickable children, each carrying its language id.
        lv_obj_t *col = s_language_col;
        const bool want_current = target == SETTINGS_BENCH_LANGUAGE_CURRENT;
        for (uint32_t i = 0; col != NULL && i < lv_obj_get_child_cnt(col); i++)
        {
            lv_obj_t *item = lv_obj_get_child(col, (int32_t)i);
            if (!lv_obj_has_flag(item, LV_OBJ_FLAG_CLICKABLE))
            {
                continue;
            }
            const bool current = (uint8_t)(uintptr_t)lv_obj_get_user_data(item) == i18n_language();
            if (current == want_current)
            {
                return obj_point(item, out);
            }
        }
        return false;
    }

    case SETTINGS_BENCH_SLIDER_BRIGHTNESS:
    case SETTINGS_BENCH_SLIDER_DIM:
    case SETTINGS_BENCH_SLIDER_TIMEOUT:
    {
        if (s_page == NULL || s_page_kind != PAGE_DISPLAY)
        {
            return false;
        }
        lv_obj_t *slider = s_display_sliders[target - SETTINGS_BENCH_SLIDER_BRIGHTNESS];
        lv_area_t c;
        lv_obj_get_coords(slider, &c);
        out->x = (lv_coord_t)(c.x1 + (int32_t)(c.x2 - c.x1) * pct / 100);
        out->y = (lv_coord_t)((c.y1 + c.y2) / 2);
        return true;
    }
    }
    return false;
}

bool settings_panel_bench_page_scroll(lv_coord_t *offset, lv_coord_t *max)
{
    if (s_page == NULL || s_page_scroll_obj == NULL || s_page_scroll_max <= 0)
    {
        return false;
    }
    *offset = s_page_scroll;
    *max = s_page_scroll_max;
    return true;
}

// Opened with the panel hidden, so closing it lands on the main screen rather than the panel.
void settings_panel_bench_show_results(void)
{
    page_drop();
    page_open(PAGE_BENCH_RESULT);
}

// The summary's Close: back to the menu the run was started from, the Dev Tools hub over the open
// panel, from where the usual swipes lead back out.
static void bench_result_close_async(void *unused)
{
    (void)unused;
    page_drop();
    lv_obj_clear_flag(s_panel, LV_OBJ_FLAG_HIDDEN);
    s_scroll = 0;
    scroll_apply();
    slide_apply(&s_panel_slide, 0);
    page_open(PAGE_DEV_HUB);
}
#endif
