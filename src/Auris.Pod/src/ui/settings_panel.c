#include "ui/settings_panel.h"

#include <string.h>

#include "pico/unique_id.h"
#ifdef POD_DEV_TOOLS
#include "hardware/clocks.h" // the benchmark summary reports the system clock
#include "pico/time.h"       // the dev-tools page's elapsed times

#include "ipc/diag_mailbox.h"
#include "ipc/state_mailbox.h"
#include "pod_state.h" // pod_link_state_t, pod_sync_state_t — the snapshot carries them as plain bytes
#include "touch/ft6146.h"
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
#include "usb_bus_probe.h"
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

static lv_obj_t *bare_obj(lv_obj_t *parent); // with the shared pieces, below

static lv_obj_t *ring_mask_create(lv_obj_t *disc)
{
    if (!s_ring_ready)
    {
        ring_tables_init();
    }
    lv_obj_t *m = bare_obj(disc);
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
    PAGE_DEV_TOOLS,
    PAGE_BENCH_CONFIRM,
    PAGE_BENCH_RESULT,
    PAGE_DRAW_PROFILE,
#endif
} page_t;

#ifdef POD_DEV_TOOLS
static void bench_start_async(void *unused); // with the panel, below

// The dev-tools page's controls, carried in each button's user data. 0 is "not a control", which is
// what a tap on anything else on the page — a card — carries.
typedef enum
{
    DEV_ACTION_NONE = 0,
    DEV_ACTION_RECORD,
    DEV_ACTION_FREEZE,
    DEV_ACTION_RESET,
    DEV_ACTION_DRAW_VIEW, // the draw-profile page's cards
} dev_action_t;

static void draw_action(dev_action_t action); // with the draw-profile page, below

static void dev_action(dev_action_t action); // with the dev-tools page, below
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
            // The only tappable targets on any page are the language entries, each carrying its
            // stable id, the dev-tools controls, each carrying its action, and the benchmark's
            // start button.
            if (s_page_kind == PAGE_LANGUAGE)
            {
                language_select((uint8_t)(uintptr_t)lv_obj_get_user_data(s_page_touch.target));
            }
#ifdef POD_DEV_TOOLS
            else if (s_page_kind == PAGE_DEV_TOOLS)
            {
                dev_action((dev_action_t)(uintptr_t)lv_obj_get_user_data(s_page_touch.target));
            }
            else if (s_page_kind == PAGE_DRAW_PROFILE)
            {
                draw_action((dev_action_t)(uintptr_t)lv_obj_get_user_data(s_page_touch.target));
            }
            else if (s_page_kind == PAGE_BENCH_CONFIRM)
            {
                // Asynchronous for page_rebuild_async's reason: it deletes the page this event is
                // still being dispatched on.
                lv_async_call(bench_start_async, NULL);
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
}

#ifdef POD_DEV_TOOLS
static void page_scroll_if_tall(lv_obj_t *col); // with the dev-tools page, below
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

// --- The dev-tools page (dev builds only) ---------------------------------------------------------
//
// Everything a developer reads off the Pod itself, in one scrolling page (docs/pod/04-display-rendering.md
// §4.9): at the top a status band naming which of the "Pod went quiet" states this is, its controls,
// then cards — link, sending, the cross-core rings, touch, and the chip's own processor, clocks,
// memory, temperature and USB bus.
//
// Costs Core 1 nothing while closed: its objects, its refresh timer and every read below exist only
// while the page does. Core 0 keeps recording meanwhile (ipc/diag_mailbox.h), so peaks reached in
// normal use are there when it opens; Start/Stop pauses that, Freeze pauses only this page.
//
// The page refreshes every DEV_REFRESH_MS, and a label is rewritten only when its text or colour
// changed, so a steady page redraws nothing and a moving one only the values that moved. The chip
// reads are slower and costlier (chip_info_read times two clocks), so they run once a second.
//
// One row per value, caption left and value right, at 18 px: two to a row, or a 24 px value, does
// not fit inside the circle. English only, whatever the Pod's language, like the benchmark pages: a
// developer tool, read into notes (user, 2026-10-11). Protocol message names are the catalog's.

#define DEV_REFRESH_MS 250u
#define DEV_CHIP_EVERY 4u // refreshes per chip read: once a second
#define DIAG_CARD_W 280   // the page column's full width (PAGE_W)
#define DIAG_INNER_W (DIAG_CARD_W - 2 * CARD_PAD)
#define RING_BAR_H 10
#define DEV_BUTTON_W 84
#define DEV_BUTTON_H 48

// A measured clock further than this from what was configured shows amber: a sign the overclock
// (docs/pod/07-toolchain-build.md §7.2) is not holding.
#define DIAG_CLOCK_TOLERANCE_PCT 1u

enum
{
    DIAG_SYNC = 0,
    DIAG_FLAGS,
    DIAG_VOLUME,
    DIAG_MUTED,
    DIAG_CONFIRMATIONS,
    DIAG_LAST_MESSAGE,
    DIAG_LAST_MESSAGE_AGE,
    DIAG_RECEIVED,
    DIAG_DROPPED_SESSION,
    DIAG_DROPPED_BOOT,
    DIAG_QUEUED,
    DIAG_STALLED,
    DIAG_BRACKET,
    DIAG_RESYNC,
    DIAG_TO_CORE0,
    DIAG_TO_CORE1,
    DIAG_RING_DROPPED,
    DIAG_INTERRUPTS,
    DIAG_READS,
    DIAG_EMPTY_READS,
    DIAG_RECOVERED,
    DIAG_WORST_LATENCY,
    DIAG_FAILED_READS,
    DIAG_READ_AVG,
    DIAG_READ_WORST,
    // Two blocks of FRAME_ROWS, finger down first (refresh_frames).
    DIAG_FRAMES_DOWN,
    DIAG_FRAMES_UP = DIAG_FRAMES_DOWN + 6,
    DIAG_CPU = DIAG_FRAMES_UP + 6,
    DIAG_VOLTAGE,
    DIAG_UPTIME,
    DIAG_RESET,
    DIAG_USB,
    DIAG_FLASH,
    DIAG_BUS,
    DIAG_HEAP,
    DIAG_FRAG,
    DIAG_STACK1,
    DIAG_TEMP_NOW,
    DIAG_TEMP_AVG5,
    DIAG_TEMP_PEAK5,
    DIAG_TEMP_BOOT,
    DIAG_USB_MOUNTS,
    DIAG_USB_UNMOUNTS,
    DIAG_USB_SUSPENDS,
    DIAG_USB_RESUMES,
    DIAG_USB_LAST,
    DIAG_USB_SINCE,
    DIAG_COUNT
};

static lv_obj_t *s_diag_value[DIAG_COUNT];
static lv_timer_t *s_diag_timer;
static uint8_t s_diag_ticks;

// The status band and the controls.
static lv_obj_t *s_dev_state;
static lv_obj_t *s_dev_mode;
static lv_obj_t *s_dev_record_label;
static lv_obj_t *s_dev_freeze_label;
static bool s_dev_frozen;

// One bar per ring: the fill is live occupancy, the marker the high-water mark.
typedef struct
{
    lv_obj_t *fill;
    lv_obj_t *peak;
    lv_coord_t fill_w;
    lv_coord_t peak_x;
} ring_bar_t;

static ring_bar_t s_ring_bar[2];

// Confirmations are the mirror's confirm_seq, protocol state other code compares, so Reset cannot
// zero them: the page counts from a baseline instead, and moves it past whatever arrived while
// recording was stopped. Static, not per page: they outlive the page, as recording does.
static uint32_t s_confirm_base;
static uint32_t s_confirm_stop_seq;

// When recording stopped: elapsed times are measured to here while it stays stopped, so nothing
// recorded moves on the page.
static uint32_t s_stopped_at_ms;

// What a recorded value is drawn in: its own colour while recording, caption grey while stopped.
static lv_color_t recorded(lv_color_t color)
{
    return pod_diag_recording() ? color : AURIS_COLOR_CAPTION;
}

// "Now" for an elapsed time on a recorded event.
static uint32_t recorded_now_ms(void)
{
    return pod_diag_recording() ? to_ms_since_boot(get_absolute_time()) : s_stopped_at_ms;
}

// `value` in units of 10^-decimals: fixed(.., 2201, 1) is "220.1".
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
        lv_snprintf(out, size, "%s%ld%s%0*ld", value < 0 ? "-" : "", (long)(a / scale), ".",
                    (int)decimals, (long)(a % scale));
    }
    return out;
}

// Only what changed is touched: setting a label's text invalidates it even when the text is the same,
// and at DEV_REFRESH_MS that would repaint every value on the page four times a second.
static void set_label(lv_obj_t *label, const char *text, lv_color_t color)
{
    if (strcmp(lv_label_get_text(label), text) != 0)
    {
        lv_label_set_text(label, text);
    }
    if (lv_obj_get_style_text_color(label, LV_PART_MAIN).full != color.full)
    {
        lv_obj_set_style_text_color(label, color, LV_PART_MAIN);
    }
}

static void set_value(unsigned which, const char *text, lv_color_t color)
{
    set_label(s_diag_value[which], text, color);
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

// The temperature figures are recorded (temp_monitor.h): grey while stopped.
static void set_celsius(unsigned which, bool valid, int16_t dc)
{
    char num[16];
    char text[24];
    if (!valid)
    {
        set_value(which, "-", recorded(AURIS_COLOR_ON_SURFACE));
        return;
    }
    lv_snprintf(text, sizeof(text), "%s \xC2\xB0" "C", fixed(num, sizeof(num), dc, 1));
    set_value(which, text, recorded(AURIS_COLOR_ON_SURFACE));
}

// hh:mm:ss, with days in front once it passes 24 hours.
static const char *duration(char *out, size_t size, uint32_t s)
{
    const uint32_t days = s / 86400u;
    if (days != 0u)
    {
        lv_snprintf(out, size, "%lu%s %02lu:%02lu:%02lu", (unsigned long)days, "d",
                    (unsigned long)((s / 3600u) % 24u), (unsigned long)((s / 60u) % 60u), (unsigned long)(s % 60u));
    }
    else
    {
        lv_snprintf(out, size, "%02lu:%02lu:%02lu", (unsigned long)(s / 3600u), (unsigned long)((s / 60u) % 60u),
                    (unsigned long)(s % 60u));
    }
    return out;
}

// A recorded count: grey while stopped.
static void set_count(unsigned which, uint32_t n)
{
    char text[12];
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)n);
    set_value(which, text, recorded(AURIS_COLOR_ON_SURFACE));
}

// The last bus event names itself with its counter's caption. Unmount and suspend show amber: they
// are the ones that mean the host is no longer talking to us. All of it is recorded
// (usb_bus_probe.h), so grey while stopped.
static void refresh_usb_bus(void)
{
    char text[32];
    usb_bus_probe_t p;
    usb_bus_probe_read(&p);

    set_count(DIAG_USB_MOUNTS, p.mounts);
    set_count(DIAG_USB_UNMOUNTS, p.unmounts);
    set_count(DIAG_USB_SUSPENDS, p.suspends);
    set_count(DIAG_USB_RESUMES, p.resumes);

    static const char *const names[] = {
        [USB_BUS_EVENT_MOUNT] = "Mounted",
        [USB_BUS_EVENT_UNMOUNT] = "Unmounted",
        [USB_BUS_EVENT_SUSPEND] = "Suspended",
        [USB_BUS_EVENT_RESUME] = "Resumed",
    };
    if (p.last == USB_BUS_EVENT_NONE)
    {
        set_value(DIAG_USB_LAST, "-", recorded(AURIS_COLOR_ON_SURFACE));
        set_value(DIAG_USB_SINCE, "-", recorded(AURIS_COLOR_ON_SURFACE));
        return;
    }
    const bool away = p.last == USB_BUS_EVENT_UNMOUNT || p.last == USB_BUS_EVENT_SUSPEND;
    set_value(DIAG_USB_LAST, names[p.last], recorded(away ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE));
    set_value(DIAG_USB_SINCE, duration(text, sizeof(text), (recorded_now_ms() - p.last_ms) / 1000u),
              recorded(AURIS_COLOR_ON_SURFACE));
}

static const char *const s_reset_text[] = {
    [CHIP_RESET_POWER_ON] = "Power-on", [CHIP_RESET_BROWN_OUT] = "Brown-out",
    [CHIP_RESET_WATCHDOG] = "Watchdog", [CHIP_RESET_SOFTWARE] = "Software",
    [CHIP_RESET_PIN] = "Reset pin",           [CHIP_RESET_DEBUG] = "Debugger",
    [CHIP_RESET_GLITCH] = "Glitch",     [CHIP_RESET_OTHER] = "Other",
};

static void chip_refresh(void)
{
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

    set_value(DIAG_UPTIME, duration(text, sizeof(text), (uint32_t)(chip.uptime_us / 1000000u)),
              AURIS_COLOR_ON_SURFACE);

    // A timeout means a core stopped beating (docs/pod/03-multicore.md §3.4), which is the one reason worth flagging.
    set_value(DIAG_RESET, s_reset_text[chip.last_reset],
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

    // Peak against size; amber past three quarters, since running out is a fault (CMakeLists.txt).
    lv_snprintf(text, sizeof(text), "%lu / %lu B", (unsigned long)chip.core1_stack_peak,
                (unsigned long)chip.core1_stack_size);
    set_value(DIAG_STACK1, text,
              chip.core1_stack_peak * 4u > chip.core1_stack_size * 3u ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE);

    temp_monitor_stats_t t;
    temp_monitor_read(&t);
    set_celsius(DIAG_TEMP_NOW, t.valid, t.now_dc);
    set_celsius(DIAG_TEMP_AVG5, t.valid, t.avg5_dc);
    set_celsius(DIAG_TEMP_PEAK5, t.valid, t.peak5_dc);
    set_celsius(DIAG_TEMP_BOOT, t.valid, t.boot_peak_dc);

    refresh_usb_bus();
}

// The catalog's own names for what Service sends, shortened only where the full name does not fit
// the row (docs/service/16-pod-protocol.md §16.1).
static const char *msg_name(uint8_t id)
{
    switch (id)
    {
    case AURIS_MSG_HANDSHAKE_REQUEST:
        return "HandshakeReq";
    case AURIS_MSG_STATE_SYNC:
        return "StateSync";
    case AURIS_MSG_SET_VOLUME:
        return "SetVolume";
    case AURIS_MSG_SET_MUTE:
        return "SetMute";
    case AURIS_MSG_HANDSHAKE_REJECTED:
        return "HandshakeRej";
    case AURIS_MSG_AUDIO_NAME:
        return "AudioName";
    case AURIS_MSG_SERVICE_STOPPING:
        return "ServiceStopping";
    case AURIS_MSG_POD_NAME:
        return "PodName";
    case AURIS_MSG_ENTER_LOADER:
        return "EnterLoader";
    default:
        return "?";
    }
}

// The headline: which of the states that all look like "the Pod went quiet" from the host this one
// is (docs/pod/04-display-rendering.md §4.9's table). The link state decides first; on a healthy
// link, an unanswered resync outranks the flags, because it is the case that looks healthy from the
// host while every gesture is reverted. "No state yet" is flags_known, NOT flags == 0: told nothing
// and told it is orphaned both carry zero flags (docs/service/06-entity-lifecycle.md §6.5).
static void refresh_status(const pod_render_state_event_t *s)
{
    const char *word;
    lv_color_t color;
    switch ((pod_link_state_t)s->link_state)
    {
    case POD_LINK_WAITING_HANDSHAKE:
        word = "Waiting";
        color = AURIS_STATUS_WARNING;
        break;
    case POD_LINK_REJECTED:
        word = "Rejected";
        color = AURIS_STATUS_ERROR;
        break;
    case POD_LINK_SERVICE_UNAVAILABLE:
        word = "No service";
        color = AURIS_STATUS_ERROR;
        break;
    case POD_LINK_UPDATING:
        word = "Updating";
        color = AURIS_STATUS_NEUTRAL;
        break;
    case POD_LINK_ACTIVE:
    default:
        if ((pod_sync_state_t)s->sync_state == POD_SYNC_UNANSWERED)
        {
            word = "Not responding";
            color = AURIS_STATUS_ERROR;
        }
        else if (!s->flags_known)
        {
            word = "No state yet";
            color = AURIS_STATUS_WARNING;
        }
        else if ((s->flags & AURIS_STATE_SYNC_FLAGS_PAIRED) == 0u)
        {
            word = "Not paired";
            color = AURIS_STATUS_NEUTRAL;
        }
        else if ((s->flags & AURIS_STATE_SYNC_FLAGS_AUDIO_AVAILABLE) == 0u)
        {
            word = "Card unavailable";
            color = AURIS_STATUS_WARNING;
        }
        else
        {
            word = "Active";
            color = AURIS_STATUS_OK;
        }
        break;
    }
    set_label(s_dev_state, word, color);
}

// The mirror Core 1 already keeps (ipc/state_mailbox.h): live even while recording is stopped.
static void refresh_link(const pod_render_state_event_t *s)
{
    char num[16];
    char text[32];

    static const char *const sync_text[] = {
        [POD_SYNC_CONFIRMED] = "Confirmed",
        [POD_SYNC_PENDING] = "Pending",
        [POD_SYNC_UNANSWERED] = "Unanswered",
    };
    const pod_sync_state_t sync = (pod_sync_state_t)s->sync_state;
    set_value(DIAG_SYNC, sync <= POD_SYNC_UNANSWERED ? sync_text[sync] : "?",
              sync == POD_SYNC_CONFIRMED ? AURIS_COLOR_ON_SURFACE
              : sync == POD_SYNC_PENDING ? AURIS_STATUS_WARNING
                                         : AURIS_STATUS_ERROR);

    // P/A/C as digits for every combination rather than named, so "P0 A0" (orphaned) and "P1 A0"
    // (paired, audio endpoint absent) stay visibly different — two separate rows of
    // docs/service/06-entity-lifecycle.md §6.2 and two separate reasons the Pod goes quiet.
    if (!s->flags_known)
    {
        set_value(DIAG_FLAGS, "-", AURIS_STATUS_WARNING);
    }
    else
    {
        lv_snprintf(text, sizeof(text), "P%u A%u C%u", (s->flags & AURIS_STATE_SYNC_FLAGS_PAIRED) ? 1u : 0u,
                    (s->flags & AURIS_STATE_SYNC_FLAGS_AUDIO_AVAILABLE) ? 1u : 0u, s->controllable ? 1u : 0u);
        set_value(DIAG_FLAGS, text, s->controllable ? AURIS_COLOR_ON_SURFACE : AURIS_STATUS_WARNING);
    }

    // The CONFIRMED values, never the provisional ones the arc shows mid-gesture: showing those
    // here would re-merge the two numbers docs/pod/02-usb-transport.md §2.8 keeps apart.
    lv_snprintf(text, sizeof(text), "%s %%", fixed(num, sizeof(num), (int32_t)(s->volume / 10u), 1));
    set_value(DIAG_VOLUME, text, AURIS_COLOR_ON_SURFACE);
    set_value(DIAG_MUTED, (s->muted ? "Yes" : "No"), AURIS_COLOR_ON_SURFACE);

    // Counted from the page's baseline, and held where it was while recording is stopped.
    const uint32_t seq = pod_diag_recording() ? s->confirm_seq : s_confirm_stop_seq;
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)(seq - s_confirm_base));
    set_value(DIAG_CONFIRMATIONS, text, recorded(AURIS_COLOR_ON_SURFACE));
}

// Core 0's figures (ipc/diag_mailbox.h). While recording is stopped they are what Core 0 last
// published, so they turn caption grey: still readable, plainly not live.
static void refresh_core0(const pod_diag_event_t *d)
{
    char num[16];
    char text[32];
    const bool live = pod_diag_recording();
    const lv_color_t normal = live ? AURIS_COLOR_ON_SURFACE : AURIS_COLOR_CAPTION;
    const lv_color_t warning = live ? AURIS_STATUS_WARNING : AURIS_COLOR_CAPTION;
    const lv_color_t error = live ? AURIS_STATUS_ERROR : AURIS_COLOR_CAPTION;

    // Link: the last frame, and how long ago — the age is what shows a Service that stopped talking.
    if (d->last_rx_id == 0u)
    {
        set_value(DIAG_LAST_MESSAGE, "-", normal);
        set_value(DIAG_LAST_MESSAGE_AGE, "-", normal);
    }
    else
    {
        set_value(DIAG_LAST_MESSAGE, msg_name(d->last_rx_id), normal);
        const uint32_t age_ms = recorded_now_ms() - d->last_rx_ms;
        if (age_ms < 60000u)
        {
            lv_snprintf(text, sizeof(text), "%s s", fixed(num, sizeof(num), (int32_t)(age_ms / 100u), 1));
        }
        else
        {
            duration(text, sizeof(text), age_ms / 1000u);
        }
        set_value(DIAG_LAST_MESSAGE_AGE, text, normal);
    }
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)d->rx_count);
    set_value(DIAG_RECEIVED, text, normal);

    // Sending. The session count is the alarm; a since-boot total inherited from an earlier session
    // is history, so amber (auris_link.h says why both exist).
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)d->tx_dropped_session);
    set_value(DIAG_DROPPED_SESSION, text, d->tx_dropped_session != 0u ? error : normal);
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)d->tx_dropped);
    set_value(DIAG_DROPPED_BOOT, text, d->tx_dropped != 0u ? warning : normal);
    lv_snprintf(text, sizeof(text), "%u", (unsigned)d->tx_pending);
    set_value(DIAG_QUEUED, text, normal);
    // The raw input to SERVICE_UNAVAILABLE (docs/service/16-pod-protocol.md §16.5).
    lv_snprintf(text, sizeof(text), "%lu ms", (unsigned long)d->tx_stall_ms);
    set_value(DIAG_STALLED, text, d->tx_stall_ms != 0u ? warning : normal);
    set_value(DIAG_BRACKET, (d->bracket_open ? "Yes" : "No"), normal);
    static const char *const resync_text[] = {"Idle", "Awaiting Service", "Awaiting answer"};
    set_value(DIAG_RESYNC, d->resync_phase < 3u ? resync_text[d->resync_phase] : "?",
              d->resync_phase != 0u ? warning : normal);

    // Rings. A dropped push is an event that no longer exists, so it outranks depth: red for that,
    // amber for a peak past half of what the ring can hold.
    const uint16_t usable = d->ring_capacity > 1u ? (uint16_t)(d->ring_capacity - 1u) : 1u;
    const uint16_t used[2] = {d->intent_used, d->inject_used};
    const uint16_t peak[2] = {d->intent_peak, d->inject_peak};
    for (unsigned i = 0; i < 2u; i++)
    {
        lv_snprintf(text, sizeof(text), "%u \xC2\xB7 %s %u", (unsigned)used[i], "peak", (unsigned)peak[i]);
        const bool deep = peak[i] * 2u > usable;
        set_value(DIAG_TO_CORE0 + i, text, deep ? warning : normal);

        ring_bar_t *bar = &s_ring_bar[i];
        const lv_coord_t fill_w = (lv_coord_t)((uint32_t)DIAG_INNER_W * (used[i] > usable ? usable : used[i]) / usable);
        if (fill_w != bar->fill_w)
        {
            bar->fill_w = fill_w;
            lv_obj_set_width(bar->fill, fill_w);
        }
        lv_coord_t peak_x = (lv_coord_t)((uint32_t)DIAG_INNER_W * (peak[i] > usable ? usable : peak[i]) / usable);
        peak_x = peak_x > DIAG_INNER_W - 3 ? DIAG_INNER_W - 3 : peak_x;
        if (peak_x != bar->peak_x)
        {
            bar->peak_x = peak_x;
            lv_obj_set_x(bar->peak, peak_x);
        }
        if (lv_obj_get_style_bg_color(bar->peak, LV_PART_MAIN).full != (deep ? warning : normal).full)
        {
            lv_obj_set_style_bg_color(bar->peak, deep ? warning : normal, LV_PART_MAIN);
        }
    }
    lv_snprintf(text, sizeof(text), "%u", (unsigned)d->ring_dropped);
    set_value(DIAG_RING_DROPPED, text, d->ring_dropped != 0u ? error : normal);
}

// Touch is this core's own (touch/ft6146.h), counted here and paused by the same Stop.
static void refresh_touch(void)
{
    char text[24];
    ft6146_stats_t t;
    ft6146_get_stats(&t);
    set_count(DIAG_INTERRUPTS, t.irq_count);
    set_count(DIAG_READS, t.reads);
    set_count(DIAG_EMPTY_READS, t.empty_reads);
    // Non-zero answers docs/pod/05-touch-interaction.md §5.4's open question: this part does
    // populate the event flag, and taps that would have been lost were rebuilt.
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)t.recovered);
    set_value(DIAG_RECOVERED, text, recorded(t.recovered != 0u ? AURIS_STATUS_OK : AURIS_COLOR_ON_SURFACE));
    lv_snprintf(text, sizeof(text), "%lu ms", (unsigned long)t.max_latency_ms);
    set_value(DIAG_WORST_LATENCY, text, recorded(AURIS_COLOR_ON_SURFACE));
    // A failed read is the bus misbehaving, not a gesture going wrong, so any at all is red.
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)t.failed_reads);
    set_value(DIAG_FAILED_READS, text, recorded(t.failed_reads != 0u ? AURIS_STATUS_ERROR : AURIS_COLOR_ON_SURFACE));
    // Read time is what Core 1 waits on the bus per read, in ms to two decimals (10 µs units).
    char num[16];
    const uint32_t attempts = t.reads + t.failed_reads;
    const uint32_t avg_us = attempts != 0u ? t.read_us_total / attempts : 0u;
    lv_snprintf(text, sizeof(text), "%s ms", fixed(num, sizeof(num), (int32_t)(avg_us / 10u), 2));
    set_value(DIAG_READ_AVG, text, recorded(AURIS_COLOR_ON_SURFACE));
    lv_snprintf(text, sizeof(text), "%s ms", fixed(num, sizeof(num), (int32_t)(t.read_us_max / 10u), 2));
    set_value(DIAG_READ_WORST, text, recorded(AURIS_COLOR_ON_SURFACE));
}

// One block of rows per frame class, in this order: frames, average, 95th, 99th, worst, touch.
enum
{
    FRAME_ROW_COUNT = 0,
    FRAME_ROW_AVG,
    FRAME_ROW_P95,
    FRAME_ROW_P99,
    FRAME_ROW_WORST,
    FRAME_ROW_TOUCH,
    FRAME_ROWS
};

_Static_assert(DIAG_FRAMES_UP - DIAG_FRAMES_DOWN == FRAME_ROWS, "a frame block is FRAME_ROWS rows");
_Static_assert(DIAG_CPU - DIAG_FRAMES_UP == FRAME_ROWS, "a frame block is FRAME_ROWS rows");

static void set_frame_ms(unsigned which, uint32_t ms_x10)
{
    char num[16];
    char text[24];
    lv_snprintf(text, sizeof(text), "%s ms", fixed(num, sizeof(num), (int32_t)ms_x10, 1));
    set_value(which, text, recorded(frame_color(ms_x10 * 100u)));
}

static void refresh_frame_block(unsigned base, const lv_port_frame_stats_t *f)
{
    char num[16];
    char text[32];
    set_count(base + FRAME_ROW_COUNT, f->frames);
    set_frame_ms(base + FRAME_ROW_AVG, f->avg_ms_x10);
    set_frame_ms(base + FRAME_ROW_P95, f->p95_ms * 10u);
    set_frame_ms(base + FRAME_ROW_P99, f->p99_ms * 10u);
    set_frame_ms(base + FRAME_ROW_WORST, f->max_ms * 10u);
    // Touch per frame, and its share of all the refresh time: what an asynchronous read gives back.
    const uint32_t per_frame_us = f->frames != 0u ? f->touch_us / f->frames : 0u;
    const uint32_t share_x10 = f->total_ms != 0u ? (uint32_t)((uint64_t)f->touch_us / f->total_ms) : 0u;
    lv_snprintf(text, sizeof(text), "%s ms, ", fixed(num, sizeof(num), (int32_t)(per_frame_us / 10u), 2));
    const size_t len = strlen(text);
    lv_snprintf(text + len, sizeof(text) - len, "%s%%", fixed(num, sizeof(num), (int32_t)share_x10, 1));
    set_value(base + FRAME_ROW_TOUCH, text, recorded(AURIS_COLOR_ON_SURFACE));
}

// Frames are this core's too (ui/lv_port.h), counted in LVGL's monitor callback.
static void refresh_frames(void)
{
    lv_port_frame_stats_t f[2];
    lv_port_frame_stats(f);
    refresh_frame_block(DIAG_FRAMES_DOWN, &f[LV_PORT_FRAMES_TOUCHED]);
    refresh_frame_block(DIAG_FRAMES_UP, &f[LV_PORT_FRAMES_UNTOUCHED]);
}

// The draw profile (ui/lv_port.h's lv_port_draw_stats): one card per finger class, a column per
// frame-rate range — slow, mid, fast — and a row per kind of drawing, the costliest in the slowest
// range first, so the top row is the first thing to fix. A tap on either card cycles both through
// three views: ms per frame, share of the range's frame time, and the single worst frame.
enum
{
    DRAW_ROW_FRAMES = 0,
    DRAW_ROW_TIME,
    DRAW_ROW_KIND0,
    DRAW_ROW_MASKED = DRAW_ROW_KIND0 + LV_PORT_DRAW_KINDS,
    DRAW_ROW_CORE0,
    DRAW_ROW_OBJ_DRAWS,
    DRAW_ROW_STYLE_READS,
    DRAW_ROWS
};

enum
{
    DRAW_VIEW_MS = 0,
    DRAW_VIEW_SHARE,
    DRAW_VIEW_WORST,
    DRAW_VIEWS
};

#define DRAW_CELL_W 54

static lv_obj_t *s_draw_view_label[2];
static lv_obj_t *s_draw_caption[2][DRAW_ROWS];
static lv_obj_t *s_draw_cell[2][DRAW_ROWS][LV_PORT_RANGES];
static uint8_t s_draw_view;

static const char *const s_draw_kind_name[LV_PORT_DRAW_KINDS] = {
    "Rect", "Rounded", "Glyphs", "Labels", "Image", "Shapes", "Layers", "Ring", "Layout", "Style",
    "Wait", "Other",
};
_Static_assert(LV_PORT_DRAW_KINDS == 12, "one name per draw kind");

// A count per frame: as is up to 9999, then in thousands with one decimal.
static const char *draw_count(char *out, size_t size, uint64_t n)
{
    if (n < 10000u)
    {
        lv_snprintf(out, size, "%lu", (unsigned long)n);
    }
    else
    {
        char num[12];
        lv_snprintf(out, size, "%sk", fixed(num, sizeof(num), (int32_t)((n + 50u) / 100u), 1));
    }
    return out;
}

// µs as ms with one decimal.
static const char *draw_ms(char *out, size_t size, uint64_t us)
{
    return fixed(out, size, (int32_t)((us + 50u) / 100u), 1);
}

// part of whole, as a percentage with no decimals.
static const char *draw_pct(char *out, size_t size, uint64_t part, uint64_t whole)
{
    lv_snprintf(out, size, "%lu%%", (unsigned long)(whole != 0u ? (part * 100u + whole / 2u) / whole : 0u));
    return out;
}

static void refresh_draw_card(unsigned card, const lv_port_draw_stats_t *st)
{
    char v[16];
    const lv_color_t normal = recorded(AURIS_COLOR_ON_SURFACE);
    const bool worst = s_draw_view == DRAW_VIEW_WORST;
    // In the worst-frame view the one frame fills its own range's column; the others show a dash.
    unsigned worst_range = LV_PORT_RANGES;
    if (worst && st->worst.frame_us != 0u)
    {
        worst_range = st->worst.frame_us > LV_PORT_RANGE_SLOW_US   ? LV_PORT_RANGE_SLOW
                      : st->worst.frame_us < LV_PORT_RANGE_FAST_US ? LV_PORT_RANGE_FAST
                                                                   : LV_PORT_RANGE_MID;
    }

    static const char *const view_name[DRAW_VIEWS] = {"ms per frame", "share of frame time", "worst frame, ms"};
    set_label(s_draw_view_label[card], view_name[s_draw_view], AURIS_COLOR_CAPTION);

    // The kinds, costliest first by the slowest range that has frames (or by the worst frame).
    unsigned order[LV_PORT_DRAW_KINDS];
    uint64_t key[LV_PORT_DRAW_KINDS];
    unsigned by = LV_PORT_RANGE_SLOW;
    while (by + 1u < LV_PORT_RANGES && st->range[by].frames == 0u)
    {
        by++;
    }
    for (unsigned k = 0; k < LV_PORT_DRAW_KINDS; k++)
    {
        order[k] = k;
        key[k] = worst ? st->worst.kind_us[k] : st->range[by].kind_us[k];
    }
    for (unsigned i = 1; i < LV_PORT_DRAW_KINDS; i++) // insertion sort, descending
    {
        const unsigned o = order[i];
        unsigned j = i;
        while (j > 0u && key[order[j - 1u]] < key[o])
        {
            order[j] = order[j - 1u];
            j--;
        }
        order[j] = o;
    }
    for (unsigned i = 0; i < LV_PORT_DRAW_KINDS; i++)
    {
        set_label(s_draw_caption[card][DRAW_ROW_KIND0 + i], s_draw_kind_name[order[i]], AURIS_COLOR_CAPTION);
    }

    uint32_t all_frames = 0;
    for (unsigned r = 0; r < LV_PORT_RANGES; r++)
    {
        all_frames += st->range[r].frames;
    }

    for (unsigned r = 0; r < LV_PORT_RANGES; r++)
    {
        const lv_port_draw_range_t *rg = &st->range[r];
        if (worst ? r != worst_range : rg->frames == 0u)
        {
            for (unsigned row = 0; row < DRAW_ROWS; row++)
            {
                set_label(s_draw_cell[card][row][r], "-", normal);
            }
            continue;
        }

        if (worst)
        {
            set_label(s_draw_cell[card][DRAW_ROW_FRAMES][r], "1", normal);
            set_label(s_draw_cell[card][DRAW_ROW_TIME][r], draw_ms(v, sizeof(v), st->worst.frame_us),
                      recorded(frame_color(st->worst.frame_us)));
            for (unsigned i = 0; i < LV_PORT_DRAW_KINDS; i++)
            {
                set_label(s_draw_cell[card][DRAW_ROW_KIND0 + i][r],
                          draw_ms(v, sizeof(v), st->worst.kind_us[order[i]]), normal);
            }
            set_label(s_draw_cell[card][DRAW_ROW_MASKED][r], draw_ms(v, sizeof(v), st->worst.masked_us), normal);
            set_label(s_draw_cell[card][DRAW_ROW_CORE0][r], draw_ms(v, sizeof(v), st->worst.core0_us), normal);
            set_label(s_draw_cell[card][DRAW_ROW_OBJ_DRAWS][r], draw_count(v, sizeof(v), st->worst.obj_draws), normal);
            set_label(s_draw_cell[card][DRAW_ROW_STYLE_READS][r], draw_count(v, sizeof(v), st->worst.style_reads),
                      normal);
            continue;
        }

        const uint64_t avg_us = rg->frame_us / rg->frames;
        if (s_draw_view == DRAW_VIEW_SHARE)
        {
            set_label(s_draw_cell[card][DRAW_ROW_FRAMES][r], draw_pct(v, sizeof(v), rg->frames, all_frames), normal);
        }
        else
        {
            lv_snprintf(v, sizeof(v), "%lu", (unsigned long)rg->frames);
            set_label(s_draw_cell[card][DRAW_ROW_FRAMES][r], v, normal);
        }
        set_label(s_draw_cell[card][DRAW_ROW_TIME][r], draw_ms(v, sizeof(v), avg_us),
                  recorded(frame_color((uint32_t)avg_us)));
        for (unsigned i = 0; i < LV_PORT_DRAW_KINDS; i++)
        {
            const uint64_t us = rg->kind_us[order[i]];
            set_label(s_draw_cell[card][DRAW_ROW_KIND0 + i][r],
                      s_draw_view == DRAW_VIEW_SHARE ? draw_pct(v, sizeof(v), us, rg->frame_us)
                                                     : draw_ms(v, sizeof(v), us / rg->frames),
                      normal);
        }
        set_label(s_draw_cell[card][DRAW_ROW_MASKED][r],
                  s_draw_view == DRAW_VIEW_SHARE ? draw_pct(v, sizeof(v), rg->masked_us, rg->frame_us)
                                                 : draw_ms(v, sizeof(v), rg->masked_us / rg->frames),
                  normal);
        // Core 0 runs alongside, so its share of this core's frame time means nothing either: ms.
        set_label(s_draw_cell[card][DRAW_ROW_CORE0][r], draw_ms(v, sizeof(v), rg->core0_us / rg->frames), normal);
        // Counts stay per frame in every view: a share of them means nothing.
        set_label(s_draw_cell[card][DRAW_ROW_OBJ_DRAWS][r], draw_count(v, sizeof(v), rg->obj_draws / rg->frames),
                  normal);
        set_label(s_draw_cell[card][DRAW_ROW_STYLE_READS][r],
                  draw_count(v, sizeof(v), rg->style_reads / rg->frames), normal);
    }
}

static void refresh_draw(void)
{
    const lv_port_draw_stats_t *st = lv_port_draw_stats();
    refresh_draw_card(0, &st[LV_PORT_FRAMES_TOUCHED]);
    refresh_draw_card(1, &st[LV_PORT_FRAMES_UNTOUCHED]);
}

// Frozen beats stopped: a frozen page shows nothing live at all, Core 0's figures included.
static void refresh_mode(void)
{
    set_label(s_dev_mode, s_dev_frozen ? "Frozen" : (pod_diag_recording() ? "" : "Recording stopped"),
              AURIS_STATUS_WARNING);
    set_label(s_dev_record_label, pod_diag_recording() ? "Stop" : "Start", AURIS_COLOR_ON_SURFACE);
    set_label(s_dev_freeze_label, (s_dev_frozen ? "Live" : "Freeze"), AURIS_COLOR_ON_SURFACE);
}

static void dev_refresh(lv_timer_t *timer)
{
    (void)timer;
    pod_render_state_event_t state;
    pod_state_mailbox_read(&state);
    pod_diag_event_t diag;
    pod_diag_mailbox_read(&diag);

    refresh_status(&state);
    refresh_link(&state);
    refresh_core0(&diag);
    refresh_touch();
    refresh_frames();
    if (s_diag_ticks == 0u)
    {
        chip_refresh();
    }
    s_diag_ticks = (uint8_t)((s_diag_ticks + 1u) % DEV_CHIP_EVERY);
}

static void dev_action(dev_action_t action)
{
    pod_render_state_event_t state;
    pod_state_mailbox_read(&state);

    switch (action)
    {
    case DEV_ACTION_RECORD:
        if (pod_diag_recording())
        {
            s_stopped_at_ms = to_ms_since_boot(get_absolute_time());
            s_confirm_stop_seq = state.confirm_seq;
            pod_diag_set_recording(false);
        }
        else
        {
            // Whatever was confirmed while stopped is not counted.
            s_confirm_base += state.confirm_seq - s_confirm_stop_seq;
            pod_diag_set_recording(true);
        }
        break;
    case DEV_ACTION_FREEZE:
        s_dev_frozen = !s_dev_frozen;
        if (s_dev_frozen)
        {
            lv_timer_pause(s_diag_timer);
        }
        else
        {
            lv_timer_resume(s_diag_timer);
        }
        break;
    case DEV_ACTION_RESET:
        // Everything recorded starts again from zero. Core 0's figures clear at its next wake, which
        // the request itself causes; the touch counters and the confirmations baseline are this
        // core's and clear now. The tap on Reset is itself a touch, so the touch card starts again
        // from that one.
        pod_diag_request_reset();
        ft6146_reset_stats();
        lv_port_frame_stats_reset();
        s_confirm_base = state.confirm_seq;
        s_confirm_stop_seq = state.confirm_seq;
        s_stopped_at_ms = to_ms_since_boot(get_absolute_time());
        break;
    case DEV_ACTION_DRAW_VIEW:
    case DEV_ACTION_NONE:
    default:
        return;
    }
    refresh_mode();
    if (!s_dev_frozen)
    {
        dev_refresh(NULL);
    }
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

static lv_obj_t *diag_card(lv_obj_t *col, const char *title)
{
    lv_obj_t *card = bench_card(col);
    lv_obj_set_width(card, DIAG_CARD_W);
    lv_obj_t *t = bench_text(card, &auris_text_18, BENCH_SECTION_COLOR, title);
    lv_obj_set_style_pad_bottom(t, 2, LV_PART_MAIN);
    return card;
}

// One "caption ........ value" line; returns the value label.
static lv_obj_t *diag_row(lv_obj_t *card, const char *caption)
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

// A ring's occupancy as a bar under its row: a track the width of the row, the live fill, and a
// thin marker at the high-water mark. Display only.
static void ring_bar(lv_obj_t *card, ring_bar_t *bar)
{
    lv_obj_t *track = bare_obj(card);
    lv_obj_set_size(track, DIAG_INNER_W, RING_BAR_H);
    lv_obj_set_style_radius(track, RING_BAR_H / 2, LV_PART_MAIN);
    lv_obj_set_style_bg_color(track, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(track, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_set_style_clip_corner(track, true, LV_PART_MAIN);
    lv_obj_add_flag(track, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(track, LV_OBJ_FLAG_CLICKABLE);

    bar->fill = bare_obj(track);
    lv_obj_set_size(bar->fill, 0, RING_BAR_H);
    lv_obj_set_style_bg_color(bar->fill, AURIS_COLOR_ON_SURFACE, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(bar->fill, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_clear_flag(bar->fill, LV_OBJ_FLAG_CLICKABLE);

    bar->peak = bare_obj(track);
    lv_obj_set_size(bar->peak, 3, RING_BAR_H);
    lv_obj_set_style_bg_color(bar->peak, AURIS_COLOR_ON_SURFACE, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(bar->peak, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_clear_flag(bar->peak, LV_OBJ_FLAG_CLICKABLE);

    bar->fill_w = 0;
    bar->peak_x = 0;
}

// One draw-profile line: a caption, then a right-aligned cell per range. Returns the caption.
static lv_obj_t *draw_row(lv_obj_t *card, const char *caption, lv_color_t color, lv_obj_t *cells[LV_PORT_RANGES],
                          const char *const values[LV_PORT_RANGES])
{
    lv_obj_t *row = bare_obj(card);
    lv_obj_set_size(row, DIAG_INNER_W, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(row, LV_FLEX_FLOW_ROW);
    lv_obj_set_flex_align(row, LV_FLEX_ALIGN_START, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
    lv_obj_add_flag(row, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(row, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_t *cap = bench_text(row, &auris_text_18, AURIS_COLOR_CAPTION, caption);
    lv_obj_set_flex_grow(cap, 1);
    for (unsigned r = 0; r < LV_PORT_RANGES; r++)
    {
        lv_obj_t *cell = bench_text(row, &auris_text_18, color, values != NULL ? values[r] : "-");
        lv_obj_set_width(cell, DRAW_CELL_W);
        lv_obj_set_style_text_align(cell, LV_TEXT_ALIGN_RIGHT, LV_PART_MAIN);
        if (cells != NULL)
        {
            cells[r] = cell;
        }
    }
    return cap;
}

// The card itself is the tap target: its rows do not take touches, so a tap anywhere on it lands here.
static void draw_card_build(lv_obj_t *card, unsigned c)
{
    lv_obj_add_flag(card, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_set_user_data(card, (void *)(uintptr_t)DEV_ACTION_DRAW_VIEW);
    s_draw_view_label[c] = bench_text(card, &auris_text_18, AURIS_COLOR_CAPTION, "");

    static const char *const ranges[LV_PORT_RANGES] = {"Slow", "Mid", "Fast"};
    draw_row(card, "", BENCH_SECTION_COLOR, NULL, ranges);
    s_draw_caption[c][DRAW_ROW_FRAMES] = draw_row(card, "Frames", AURIS_COLOR_ON_SURFACE, s_draw_cell[c][DRAW_ROW_FRAMES], NULL);
    s_draw_caption[c][DRAW_ROW_TIME] = draw_row(card, "Frame", AURIS_COLOR_ON_SURFACE, s_draw_cell[c][DRAW_ROW_TIME], NULL);
    for (unsigned k = 0; k < LV_PORT_DRAW_KINDS; k++)
    {
        s_draw_caption[c][DRAW_ROW_KIND0 + k] = draw_row(card, s_draw_kind_name[k], AURIS_COLOR_ON_SURFACE,
                                                         s_draw_cell[c][DRAW_ROW_KIND0 + k], NULL);
    }
    s_draw_caption[c][DRAW_ROW_MASKED] = draw_row(card, "Masked", AURIS_COLOR_ON_SURFACE, s_draw_cell[c][DRAW_ROW_MASKED], NULL);
    s_draw_caption[c][DRAW_ROW_CORE0] =
        draw_row(card, "Core 0", AURIS_COLOR_ON_SURFACE, s_draw_cell[c][DRAW_ROW_CORE0], NULL);
    s_draw_caption[c][DRAW_ROW_OBJ_DRAWS] =
        draw_row(card, "Objects", AURIS_COLOR_ON_SURFACE, s_draw_cell[c][DRAW_ROW_OBJ_DRAWS], NULL);
    s_draw_caption[c][DRAW_ROW_STYLE_READS] =
        draw_row(card, "Lookups", AURIS_COLOR_ON_SURFACE, s_draw_cell[c][DRAW_ROW_STYLE_READS], NULL);
}

// A pill-shaped control. Bubbling, like a language entry: the tap is recognised in page_event_cb,
// by distance, and a drag that starts on it still scrolls or closes the page.
static lv_obj_t *dev_button(lv_obj_t *row, dev_action_t action)
{
    lv_obj_t *b = bare_obj(row);
    lv_obj_set_size(b, DEV_BUTTON_W, DEV_BUTTON_H);
    lv_obj_set_style_radius(b, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON_PRESSED, LV_STATE_PRESSED);
    lv_obj_set_style_bg_opa(b, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_add_flag(b, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_set_user_data(b, (void *)(uintptr_t)action);

    lv_obj_t *label = text_label(b, &auris_text_18, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(label, "");
    lv_obj_center(label);
    return label;
}

static void page_build_dev_tools(void)
{
    lv_obj_t *col = page_column(10);
    lv_obj_t *title = text_label(col, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(title, "Dev tools");
    lv_obj_set_style_pad_bottom(title, 8, LV_PART_MAIN); // as page_title

    // The status band: one word in its status colour, and under it what the page itself is doing.
    s_dev_state = text_label(col, &auris_text_24, AURIS_STATUS_NEUTRAL);
    lv_label_set_text(s_dev_state, "");
    s_dev_mode = text_label(col, &auris_text_18, AURIS_STATUS_WARNING);
    lv_label_set_text(s_dev_mode, "");

    lv_obj_t *controls = bare_obj(col);
    lv_obj_set_size(controls, LV_SIZE_CONTENT, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(controls, LV_FLEX_FLOW_ROW);
    lv_obj_set_style_pad_column(controls, 8, LV_PART_MAIN);
    lv_obj_set_style_pad_bottom(controls, 4, LV_PART_MAIN);
    lv_obj_add_flag(controls, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(controls, LV_OBJ_FLAG_CLICKABLE);
    s_dev_record_label = dev_button(controls, DEV_ACTION_RECORD);
    s_dev_freeze_label = dev_button(controls, DEV_ACTION_FREEZE);
    lv_label_set_text(dev_button(controls, DEV_ACTION_RESET), "Reset");

    lv_obj_t *link = diag_card(col, "Link");
    s_diag_value[DIAG_SYNC] = diag_row(link, "Sync");
    s_diag_value[DIAG_FLAGS] = diag_row(link, "Flags");
    s_diag_value[DIAG_VOLUME] = diag_row(link, "Volume");
    s_diag_value[DIAG_MUTED] = diag_row(link, "Muted");
    s_diag_value[DIAG_CONFIRMATIONS] = diag_row(link, "Confirmations");
    s_diag_value[DIAG_LAST_MESSAGE] = diag_row(link, "Last message");
    s_diag_value[DIAG_LAST_MESSAGE_AGE] = diag_row(link, "Elapsed");
    s_diag_value[DIAG_RECEIVED] = diag_row(link, "Received");

    lv_obj_t *sending = diag_card(col, "Sending");
    s_diag_value[DIAG_DROPPED_SESSION] = diag_row(sending, "Lost, session");
    s_diag_value[DIAG_DROPPED_BOOT] = diag_row(sending, "Lost, total");
    s_diag_value[DIAG_QUEUED] = diag_row(sending, "Queued");
    s_diag_value[DIAG_STALLED] = diag_row(sending, "In flight for");
    s_diag_value[DIAG_BRACKET] = diag_row(sending, "Change open");
    s_diag_value[DIAG_RESYNC] = diag_row(sending, "Resync");

    lv_obj_t *rings = diag_card(col, "Core rings");
    s_diag_value[DIAG_TO_CORE0] = diag_row(rings, "To core 0");
    ring_bar(rings, &s_ring_bar[0]);
    s_diag_value[DIAG_TO_CORE1] = diag_row(rings, "To core 1");
    ring_bar(rings, &s_ring_bar[1]);
    s_diag_value[DIAG_RING_DROPPED] = diag_row(rings, "Lost");

    lv_obj_t *touch = diag_card(col, "Touch");
    s_diag_value[DIAG_INTERRUPTS] = diag_row(touch, "Interrupts");
    s_diag_value[DIAG_READS] = diag_row(touch, "Reads");
    s_diag_value[DIAG_EMPTY_READS] = diag_row(touch, "Empty reads");
    s_diag_value[DIAG_RECOVERED] = diag_row(touch, "Recovered taps");
    s_diag_value[DIAG_WORST_LATENCY] = diag_row(touch, "Worst latency");
    s_diag_value[DIAG_FAILED_READS] = diag_row(touch, "Failed reads");
    s_diag_value[DIAG_READ_AVG] = diag_row(touch, "Read time");
    s_diag_value[DIAG_READ_WORST] = diag_row(touch, "Slowest read");

    static const char *const frame_captions[FRAME_ROWS] = {"Frames", "Average", "95th", "99th", "Worst", "Touch reads"};
    lv_obj_t *down = diag_card(col, "Frames, finger down");
    lv_obj_t *up = diag_card(col, "Frames, finger up");
    for (unsigned i = 0; i < FRAME_ROWS; i++)
    {
        s_diag_value[DIAG_FRAMES_DOWN + i] = diag_row(down, frame_captions[i]);
    }
    for (unsigned i = 0; i < FRAME_ROWS; i++)
    {
        s_diag_value[DIAG_FRAMES_UP + i] = diag_row(up, frame_captions[i]);
    }

    lv_obj_t *cpu = diag_card(col, "Processor");
    s_diag_value[DIAG_CPU] = diag_row(cpu, "CPU clock");
    s_diag_value[DIAG_VOLTAGE] = diag_row(cpu, "Core voltage");
    s_diag_value[DIAG_UPTIME] = diag_row(cpu, "Uptime");
    s_diag_value[DIAG_RESET] = diag_row(cpu, "Last reset");

    lv_obj_t *clocks = diag_card(col, "Clocks");
    s_diag_value[DIAG_USB] = diag_row(clocks, "USB");
    s_diag_value[DIAG_FLASH] = diag_row(clocks, "Flash");
    s_diag_value[DIAG_BUS] = diag_row(clocks, "Display bus");

    lv_obj_t *mem = diag_card(col, "Memory");
    s_diag_value[DIAG_HEAP] = diag_row(mem, "UI heap");
    s_diag_value[DIAG_FRAG] = diag_row(mem, "Fragmentation");
    s_diag_value[DIAG_STACK1] = diag_row(mem, "Core 1 stack");

    lv_obj_t *temp = diag_card(col, "Chip temperature");
    s_diag_value[DIAG_TEMP_NOW] = diag_row(temp, "Now");
    s_diag_value[DIAG_TEMP_BOOT] = diag_row(temp, "Overall peak");
    s_diag_value[DIAG_TEMP_AVG5] = diag_row(temp, "5 min average");
    s_diag_value[DIAG_TEMP_PEAK5] = diag_row(temp, "5 min peak");

    lv_obj_t *usb = diag_card(col, "USB bus");
    s_diag_value[DIAG_USB_LAST] = diag_row(usb, "Last event");
    s_diag_value[DIAG_USB_SINCE] = diag_row(usb, "Elapsed");
    s_diag_value[DIAG_USB_MOUNTS] = diag_row(usb, "Mounted");
    s_diag_value[DIAG_USB_UNMOUNTS] = diag_row(usb, "Unmounted");
    s_diag_value[DIAG_USB_SUSPENDS] = diag_row(usb, "Suspended");
    s_diag_value[DIAG_USB_RESUMES] = diag_row(usb, "Resumed");

    // On the page's column, not on one of its cards: a card can be added, moved or removed without
    // the timer losing its owner, which is how it once outlived the page and wrote into freed labels.
    // LVGL sends DELETE to the column before freeing its children, so no refresh can land between.
    lv_obj_add_event_cb(col, diag_section_deleted, LV_EVENT_DELETE, NULL);

    // A page rebuilt for a language change opens live again: Freeze belongs to the page, not to the
    // Pod. Recording is the Pod's and is left as it is.
    s_dev_frozen = false;
    s_diag_ticks = 0;
    refresh_mode();
    dev_refresh(NULL);
    s_diag_timer = lv_timer_create(dev_refresh, DEV_REFRESH_MS, NULL);

    page_scroll_if_tall(col);
}

// The draw profile has its own page: its two cards are some 130 objects, and on the dev-tools page
// they ran LVGL's heap out (hardware, 2026-10-11). It follows the dev-tools page's recording — a
// stopped recording shows grey here too — and has its own Reset, which clears the frame cards with
// it, since both count the same refreshes.
static lv_timer_t *s_draw_timer;

static void draw_refresh_cb(lv_timer_t *timer)
{
    (void)timer;
    refresh_draw();
}

static void draw_section_deleted(lv_event_t *e)
{
    (void)e;
    if (s_draw_timer != NULL)
    {
        lv_timer_del(s_draw_timer);
        s_draw_timer = NULL;
    }
}

static void draw_action(dev_action_t action)
{
    switch (action)
    {
    case DEV_ACTION_RESET:
        lv_port_frame_stats_reset();
        break;
    case DEV_ACTION_DRAW_VIEW:
        s_draw_view = (uint8_t)((s_draw_view + 1u) % DRAW_VIEWS);
        break;
    default:
        return;
    }
    refresh_draw();
}

static void page_build_draw_profile(void)
{
    lv_obj_t *col = page_column(10);
    lv_obj_t *title = text_label(col, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(title, "Draw time");
    lv_obj_set_style_pad_bottom(title, 8, LV_PART_MAIN); // as page_title

    lv_obj_t *controls = bare_obj(col);
    lv_obj_set_size(controls, LV_SIZE_CONTENT, LV_SIZE_CONTENT);
    lv_obj_set_style_pad_bottom(controls, 4, LV_PART_MAIN);
    lv_obj_add_flag(controls, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(controls, LV_OBJ_FLAG_CLICKABLE);
    lv_label_set_text(dev_button(controls, DEV_ACTION_RESET), "Reset");

    static const char *const titles[2] = {"Finger down", "Finger up"};
    for (unsigned c = 0; c < 2u; c++)
    {
        draw_card_build(diag_card(col, titles[c]), c);
    }

    lv_obj_add_event_cb(col, draw_section_deleted, LV_EVENT_DELETE, NULL);
    refresh_draw();
    s_draw_timer = lv_timer_create(draw_refresh_cb, DEV_REFRESH_MS, NULL);

    page_scroll_if_tall(col);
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
    case PAGE_DEV_TOOLS:
        page_build_dev_tools();
        break;
    case PAGE_BENCH_CONFIRM:
        page_build_bench_confirm();
        break;
    case PAGE_BENCH_RESULT:
        page_build_bench_result();
        break;
    case PAGE_DRAW_PROFILE:
        page_build_draw_profile();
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
    BUTTON_DEV,
    BUTTON_BENCH,
    BUTTON_DRAW,
#endif
} button_t;

// The buttons in display order. `icon` NULL: a developer tool with no glyph of its own, labelled
// with `text` in the monospace font instead.
typedef struct
{
    const char *icon;
    const char *text;
    button_t which;
} button_def_t;

static const button_def_t s_buttons[] = {
    {AURIS_ICON_DISPLAY, NULL, BUTTON_DISPLAY},
    {AURIS_ICON_ROTATE, NULL, BUTTON_ROTATE},
    {AURIS_ICON_LANGUAGE, NULL, BUTTON_LANGUAGE},
    {AURIS_ICON_INFO, NULL, BUTTON_INFO},
#ifdef POD_DEV_TOOLS
    {AURIS_ICON_DEV_TOOLS, NULL, BUTTON_DEV},
    {NULL, "BENCH", BUTTON_BENCH},
    {NULL, "DRAW", BUTTON_DRAW},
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
    case BUTTON_DEV:
        page_open(PAGE_DEV_TOOLS);
        break;
    case BUTTON_BENCH:
        page_open(PAGE_BENCH_CONFIRM);
        break;
    case BUTTON_DRAW:
        page_open(PAGE_DRAW_PROFILE);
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
    lv_obj_t *b = bare_obj(row);
    lv_obj_set_size(b, BUTTON_D, BUTTON_D);
    lv_obj_set_style_radius(b, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON_PRESSED, LV_STATE_PRESSED);
    lv_obj_set_style_bg_opa(b, LV_OPA_COVER, LV_PART_MAIN);
    // Bubbling hands every press to panel_event_cb, which is what lets a drag that starts on a
    // button still scroll the list or close the panel.
    lv_obj_add_flag(b, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_set_user_data(b, (void *)(uintptr_t)def->which);

    lv_obj_t *glyph =
        text_label(b, def->icon != NULL ? &auris_icons_48 : &lv_font_unscii_16, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(glyph, def->icon != NULL ? def->icon : def->text);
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
    // upward (docs/pod/04-display-rendering.md §4.5) — and push the buttons up with them (panel_layout).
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
