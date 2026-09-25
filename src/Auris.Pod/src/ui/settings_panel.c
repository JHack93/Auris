#include "ui/settings_panel.h"

#include <string.h>

#include "pico/unique_id.h"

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
#include "ui/text_wrap.h"

// ---------------------------------------------------------------------------------------------
// Geometry
//
// The panel and every page are full-size discs, the same circle as the panel glass, so what slides
// in reads as a second surface rather than as a rectangle crossing a round screen.
// ---------------------------------------------------------------------------------------------

#define DISC_D CO5300_WIDTH

// The buttons. 104 px is ~8 mm at 326 ppi, a comfortable finger target; two to a row with a 24 px
// gap is 232 px, which fits the chord everywhere inside the viewport below.
#define BUTTON_D 104
#define BUTTON_GAP 24
#define BUTTON_COLUMNS 2
#define CONTENT_W (BUTTON_COLUMNS * BUTTON_D + (BUTTON_COLUMNS - 1) * BUTTON_GAP)

// The window the buttons scroll inside: from 170 px above centre to 120 px below it, where the
// status at the bottom begins. The circle's chord is at least 318 px everywhere in that band, so a
// button can never be cut by the panel's edge — only by the viewport's, which is a straight line.
#define VIEW_TOP (-170)
#define VIEW_BOTTOM 120
#define VIEW_W CONTENT_W
#define VIEW_H (VIEW_BOTTOM - VIEW_TOP)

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

    lv_coord_t sample_pos[VELOCITY_SAMPLES];
    uint32_t sample_t[VELOCITY_SAMPLES];
    uint8_t samples;
    uint8_t next;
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
    s->samples = 0;
    s->next = 0;
}

// Records a position without moving the disc and without clamping it to the travel — for where the
// finger was when the press BEGAN. A quick flick can start and end between two slow frames of a
// full-screen slide, so it may deliver no more than one sample of its own; this one is what still
// gives it a speed (hardware, 2026-09-25: faster gestures failed ~90% of the time without it).
static void slide_sample_raw(slide_t *s, lv_coord_t pos, uint32_t t)
{
    s->sample_pos[s->next] = pos;
    s->sample_t[s->next] = t;
    s->next = (uint8_t)((s->next + 1u) % VELOCITY_SAMPLES);
    if (s->samples < VELOCITY_SAMPLES)
    {
        s->samples++;
    }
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
    if (s->samples < 2)
    {
        return 0;
    }
    const uint8_t newest = (uint8_t)((s->next + VELOCITY_SAMPLES - 1u) % VELOCITY_SAMPLES);
    const uint32_t now = s->sample_t[newest];

    // The oldest sample still inside the window, but never fewer than two. A finger held still
    // before lifting needs no special case: LVGL keeps reporting it while pressed, so the window
    // fills with samples at one position and the speed comes out as zero on its own.
    uint8_t oldest = (uint8_t)((newest + VELOCITY_SAMPLES - 1u) % VELOCITY_SAMPLES);
    for (uint8_t i = 2; i < s->samples; i++)
    {
        const uint8_t k = (uint8_t)((newest + VELOCITY_SAMPLES - i) % VELOCITY_SAMPLES);
        if (now - s->sample_t[k] > VELOCITY_WINDOW_MS)
        {
            break;
        }
        oldest = k;
    }

    const uint32_t dt = now - s->sample_t[oldest];
    if (dt == 0u)
    {
        return 0;
    }
    const int32_t moved = (int32_t)s->sample_pos[newest] - (int32_t)s->sample_pos[oldest];
    // Toward shown is toward 0, i.e. against the sign of `hidden`.
    const int32_t toward = s->hidden < 0 ? moved : -moved;
    return toward * 1000 / (int32_t)dt;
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
} page_t;

static slide_t s_page_slide;
static lv_obj_t *s_page;
static page_t s_page_kind;
static touch_track_t s_page_touch;
static bool s_page_swiping;

static void page_build(page_t kind);

static void page_settled(bool shown)
{
    if (shown)
    {
        return;
    }
    // Gone: nothing of it is kept, so a page costs nothing while closed and is always built in the
    // current language.
    lv_port_backlight_preview(-1);
    lv_obj_del_async(s_page);
    s_page = NULL;
    s_page_slide.obj = NULL;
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
    lv_obj_clean(s_page);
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
        s_page_slide.from_shown = (s_page_slide.pos == 0);
        slide_samples_reset(&s_page_slide);
        slide_sample_raw(&s_page_slide, s_page_slide.pos, press_time());
        break;

    case LV_EVENT_PRESSING:
        if (!track_moved(&s_page_touch, &p))
        {
            break;
        }
        if (!s_page_swiping)
        {
            const lv_coord_t dx = (lv_coord_t)(p.x - s_page_touch.origin.x);
            const lv_coord_t dy = (lv_coord_t)(p.y - s_page_touch.origin.y);
            if (abs_coord(dx) < abs_coord(dy) && s_page_slide.pos == 0)
            {
                break; // a vertical drag is not a way to close a page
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
        if (s_page_swiping)
        {
            // The lift point is a sample too — see settings_panel_pull_end's caller.
            slide_track(&s_page_slide, (lv_coord_t)(s_page_slide.pos + (p.x - s_page_touch.last.x)));
            slide_release(&s_page_slide);
        }
        else if (s_page_slide.pos != 0)
        {
            slide_to(&s_page_slide, true); // grabbed mid-slide and let go without moving
        }
        else if (code == LV_EVENT_RELEASED && !s_page_touch.moved && s_page_touch.target != s_page &&
                 s_page_kind == PAGE_LANGUAGE)
        {
            // The only bubbling targets on any page are the language entries, each carrying its
            // stable id.
            language_select((uint8_t)(uintptr_t)lv_obj_get_user_data(s_page_touch.target));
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
    }
}

// ---------------------------------------------------------------------------------------------
// The panel
// ---------------------------------------------------------------------------------------------

static slide_t s_panel_slide;
static lv_obj_t *s_panel;
static lv_obj_t *s_viewport;
static lv_obj_t *s_content;
static lv_obj_t *s_status_icon;
static lv_obj_t *s_status_label;

static touch_track_t s_panel_touch;

// Where the main screen's drag stood when it became a pull, so the panel starts under the finger.
static lv_coord_t s_pull_origin;

// The button list's scroll, measured UP from its bottom end: 0 shows the last buttons, which is
// where the panel always opens (user's spec), and s_scroll_max shows the first ones. Scrolling is
// done here rather than by LVGL because the same drag has to be split between the list and the
// panel itself — see apply_panel_step.
static lv_coord_t s_scroll;
static lv_coord_t s_scroll_max;
static lv_coord_t s_content_base_y;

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
} button_t;

static void scroll_apply(void)
{
    lv_obj_set_y(s_content, (lv_coord_t)(s_content_base_y + s_scroll));
}

static void panel_settled(bool shown)
{
    if (shown)
    {
        return;
    }
    lv_obj_add_flag(s_panel, LV_OBJ_FLAG_HIDDEN);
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

    if (pos != s_panel_slide.pos || s_panel_slide.samples > 0)
    {
        slide_track(&s_panel_slide, pos);
    }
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
        else if (code == LV_EVENT_RELEASED && !s_panel_touch.moved && s_panel_touch.target != s_panel)
        {
            button_activate((button_t)(uintptr_t)lv_obj_get_user_data(s_panel_touch.target));
        }
        break;

    default:
        break;
    }
}

static void panel_button(const char *icon, button_t which)
{
    lv_obj_t *b = bare_obj(s_content);
    lv_obj_set_size(b, BUTTON_D, BUTTON_D);
    lv_obj_set_style_radius(b, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON_PRESSED, LV_STATE_PRESSED);
    lv_obj_set_style_bg_opa(b, LV_OPA_COVER, LV_PART_MAIN);
    // Bubbling hands every press to panel_event_cb, which is what lets a drag that starts on a
    // button still scroll the list or close the panel.
    lv_obj_add_flag(b, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_set_user_data(b, (void *)(uintptr_t)which);

    lv_obj_t *glyph = text_label(b, &auris_icons_48, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(glyph, icon);
    lv_obj_center(glyph);
}

void settings_panel_init(void)
{
    // The discs move partly off screen, which would otherwise make LVGL's top layer scrollable
    // and let a drag scroll it (see disc_create).
    lv_obj_clear_flag(lv_layer_top(), LV_OBJ_FLAG_SCROLLABLE);

    s_panel = disc_create();
    lv_obj_add_event_cb(s_panel, panel_event_cb, LV_EVENT_ALL, NULL);

    // The window the buttons scroll in. It clips its children, which is all the scrolling needs.
    s_viewport = bare_obj(s_panel);
    lv_obj_set_size(s_viewport, VIEW_W, VIEW_H);
    lv_obj_align(s_viewport, LV_ALIGN_CENTER, 0, (VIEW_TOP + VIEW_BOTTOM) / 2);
    lv_obj_add_flag(s_viewport, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(s_viewport, LV_OBJ_FLAG_CLICKABLE);

    s_content = bare_obj(s_viewport);
    lv_obj_set_size(s_content, CONTENT_W, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(s_content, LV_FLEX_FLOW_ROW_WRAP);
    lv_obj_set_style_pad_column(s_content, BUTTON_GAP, LV_PART_MAIN);
    lv_obj_set_style_pad_row(s_content, BUTTON_GAP, LV_PART_MAIN);
    lv_obj_add_flag(s_content, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(s_content, LV_OBJ_FLAG_CLICKABLE);

    panel_button(AURIS_ICON_DISPLAY, BUTTON_DISPLAY);
    panel_button(AURIS_ICON_ROTATE, BUTTON_ROTATE);
    panel_button(AURIS_ICON_LANGUAGE, BUTTON_LANGUAGE);
    panel_button(AURIS_ICON_INFO, BUTTON_INFO);

    // The list's extent is known only after layout. A list shorter than its window is centred in
    // it and cannot scroll; a longer one is aligned to the window's bottom and scrolls up from
    // there.
    lv_obj_update_layout(s_content);
    const lv_coord_t content_h = lv_obj_get_height(s_content);
    if (content_h <= VIEW_H)
    {
        s_content_base_y = (lv_coord_t)((VIEW_H - content_h) / 2);
        s_scroll_max = 0;
    }
    else
    {
        s_content_base_y = (lv_coord_t)(VIEW_H - content_h);
        s_scroll_max = (lv_coord_t)(content_h - VIEW_H);
    }
    s_scroll = 0;
    scroll_apply();

    s_status_label = text_label(s_panel, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_obj_set_width(s_status_label, STATUS_W);
    lv_label_set_long_mode(s_status_label, LV_LABEL_LONG_WRAP);
    lv_label_set_text(s_status_label, "");

    s_status_icon = text_label(s_panel, &auris_icons_48, AURIS_STATUS_NEUTRAL);
    lv_obj_align(s_status_icon, LV_ALIGN_CENTER, 0, STATUS_Y);
    lv_obj_add_flag(s_status_icon, LV_OBJ_FLAG_HIDDEN);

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
        return;
    }

    strncpy(s_shown_alias, alias, sizeof(s_shown_alias) - 1);
    s_shown_alias[sizeof(s_shown_alias) - 1] = '\0';

    // Same layout rule as the main screen's name: one line where it always sits, two lines grow
    // upward (§4.5).
    char wrapped[TEXT_WRAP_MAX_OUT];
    const uint8_t lines = text_wrap_two_lines(s_shown_alias, &auris_text_24, STATUS_W, wrapped);
    lv_label_set_text(s_status_label, wrapped);
    const lv_coord_t line_h = lv_font_get_line_height(&auris_text_24);
    lv_obj_align(s_status_label, LV_ALIGN_CENTER, 0, (lv_coord_t)(STATUS_Y - ((lines - 1) * line_h) / 2));

    lv_obj_add_flag(s_status_icon, LV_OBJ_FLAG_HIDDEN);
    lv_obj_clear_flag(s_status_label, LV_OBJ_FLAG_HIDDEN);
}
