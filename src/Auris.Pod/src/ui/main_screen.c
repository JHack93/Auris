#include "ui/main_screen.h"

#include "lvgl.h"

#include "auris_protocol.h" // AURIS_VOLUME_FULL_SCALE — the wire's volume scale, not a UI choice
#include "display/co5300.h"
#include "ipc/rings.h"
#include "pod_state.h" // pod_link_state_t — the snapshot carries it as a plain uint8_t
#include "ui/auris_icons.h"
#include "ui/input_tunables.h"

// ---------------------------------------------------------------------------------------------
// Geometry
//
// The numbers matter to each other, not individually, so they are derived rather than listed:
// the touch circle is the arc's inner edge minus a safety gap, and the visible disc is smaller
// again. The user's rule is that almost the whole area inside the arc toggles mute, while the
// icon that shows it is much smaller — so the hit area and the artwork are deliberately not the
// same shape or size.
// ---------------------------------------------------------------------------------------------

#define ARC_OUTER_D 452 // 7 px clear of the panel rim, so anti-aliased edges never touch it
#define ARC_WIDTH 24

// The sweep, as constants rather than read back from the widget: v8 has getters for the background
// angles but none for the rotation, so half the decomposition would come from the widget and half
// from here. One source for all three keeps arc_jump_to_point's arithmetic honest.
#define ARC_ROTATION 135
#define ARC_BG_START 0
#define ARC_BG_END 270
#define ARC_RANGE_DEG (ARC_BG_END - ARC_BG_START)

#define ARC_INNER_R ((ARC_OUTER_D / 2) - ARC_WIDTH) // 202

// The gap between the arc's inner edge and the mute button's hit circle. Without it a finger
// aiming at the very edge of the button would land on the slider and move the volume instead.
#define TOUCH_GAP 14
#define TOUCH_R (ARC_INNER_R - TOUCH_GAP) // 188
#define TOUCH_D (TOUCH_R * 2)

// The visible button. Its corners are NOT the hit area: the object below is a 376 px square whose
// corners reach radius 266, well past the arc's inner edge at 202 — which is exactly why the hit
// test below is circular. A square hit area would steal the slider wherever the two overlap.
#define DISC_D 220
#define DISC_PRESSED_D 200 // ~9% smaller; at 326 ppi "a few pixels" would not register at all

// The tap-versus-drag threshold, the arc's dead-gap tolerance and its slew rate all live in
// ui/input_tunables.h. They are calibration rather than layout: the geometry above is fixed by the
// panel, those are fixed by fingers.
//
// The threshold is why LVGL's own LV_EVENT_CLICKED is not usable for the mute area: it fires
// whenever the release lands on the same object, which a downward swipe starting in the middle of
// a 376 px button does. It is also the hook the settings swipe-down will attach to (§5.2).

#define SHRINK_MS 120
#define REBOUND_MS 200

// Provisional palette, as in smoke_screen.c: the real AURIS_COLOR_*/AURIS_STATUS_* tokens (§4.5)
// arrive with the theme work.
#define COLOR_ACCENT lv_color_hex(0xB03030)
#define COLOR_ON_SURFACE lv_color_hex(0xC8C8C8)
#define COLOR_SURFACE lv_color_hex(0x2A2A2A)
#define COLOR_ARC_TRACK lv_color_hex(0x202020)

// The fixed status palette (§4.5). Deliberately NOT theme colours: these never share a screen with
// the themed operational view, which is exactly what lets the accent be red without a fault also
// meaning "the user muted something". Neutral for waiting, amber for recoverable, red for stuck.
#define STATUS_NEUTRAL lv_color_hex(0xC8C8C8)
#define STATUS_WARNING lv_color_hex(0xE0A030)
#define STATUS_ERROR lv_color_hex(0xD03030)
#define STATUS_OK lv_color_hex(0x30B050)

#define SPINNER_D 116 // ~1/4 of the panel diameter, per §4.5

// The arc works in percent, not in the protocol's basis points.
//
// A 0..10000 arc would emit a value change for almost every pixel of finger travel, flooding the
// intent ring and the 1 ms Interrupt endpoint with steps no one can perceive — the flood §5.3 says
// to coalesce before it crosses to Core 0. Percent coalesces it at the source instead, for free
// and with no timer. The cost is real and worth stating: a Service-confirmed 4567 bp displays, and
// re-sends on the next gesture, as 4500. That only ever happens when the user is already choosing
// a new value, so it is a rounding of the starting point rather than a silent correction.
#define ARC_MAX 100
#define BP_PER_PERCENT (AURIS_VOLUME_FULL_SCALE / ARC_MAX)

static lv_obj_t *s_arc;
static lv_obj_t *s_disc;
static lv_obj_t *s_icon;
static lv_obj_t *s_touch;
static lv_obj_t *s_link_ok;

static lv_obj_t *s_status;      // replaces the controls entirely; never shown alongside them
static lv_obj_t *s_status_icon;
static lv_obj_t *s_status_text;
static lv_obj_t *s_spinner;

// What the screen is showing. "No controllable state, no controls" (§4.5): whenever there is
// nothing to control the audio controls are not dimmed or left stale, they are REPLACED — which
// opts the user out of producing intent that has no counterpart, at the only place a person can
// be stopped, before the gesture starts.
typedef enum
{
    VIEW_CONTROLS = 0,
    VIEW_NO_SERVICE,
    VIEW_BAD_FIRMWARE,
    VIEW_NO_PAIRING,
    VIEW_NO_ENDPOINT,
    VIEW_UNANSWERED,
} view_t;

static view_t s_view = VIEW_CONTROLS;
static bool s_view_valid; // forces the first apply through, whatever s_view happens to equal

// Gated on CONTROLLABLE, not on the link being up: an orphaned Pod, or one whose audio endpoint is
// gone, has no live counterpart for intent and must emit none (§2.7). §4.5 will eventually remove
// the controls entirely in those states; until it does, this is the backstop that keeps a touch
// from producing a bracket nobody is listening to.
static bool s_controllable;

static bool s_muted;          // what is currently DISPLAYED — provisional after a gesture (§2.8)
static uint16_t s_volume_pct; // ditto

// Which confirmation the displayed values came from. 0 is deliberately not a value Core 0 can
// publish (pod_state.c seeds confirm_seq at 1), so the first snapshot after boot always counts as
// new and the widgets are never left showing defaults nobody chose.
static uint32_t s_adopted_seq;

// Press tracking for the mute area.
static bool s_press_moved;
static lv_point_t s_press_origin;

// Whether the arc gesture in progress actually opened a bracket.
//
// Not bookkeeping for its own sake: a press can legitimately be refused (not controllable, or
// landing in the dead gap below), and LVGL's arc will still track the finger afterwards. Without
// this, those value changes would go out as deltas with no ChangeStart in front of them, breaking
// the invariant that no delta ever appears outside a bracket (§2.7).
static bool s_arc_bracket;

static void emit(pod_intent_kind_t kind, uint16_t value)
{
    pod_intent_event_t intent = {.kind = (uint8_t)kind, .value = value};
    (void)event_ring_push(&g_intent_ring, &intent);
}

// ---------------------------------------------------------------------------------------------
// Mute button
// ---------------------------------------------------------------------------------------------

// Circular hit testing. LVGL's default is the object's rectangle, and this object's rectangle
// overlaps the slider at all four corners.
//
// Rejecting here does not swallow the touch: lv_indev_search_obj returns NULL for a child whose
// hit test fails and its parent's loop carries on to the next sibling, so a corner press falls
// through to the arc underneath — which is where the user wants it.
static void hit_test_cb(lv_event_t *e)
{
    lv_hit_test_info_t *info = lv_event_get_hit_test_info(e);

    lv_area_t coords;
    lv_obj_get_coords(lv_event_get_target(e), &coords);

    const int32_t cx = (coords.x1 + coords.x2) / 2;
    const int32_t cy = (coords.y1 + coords.y2) / 2;
    const int32_t dx = info->point->x - cx;
    const int32_t dy = info->point->y - cy;

    info->res = (dx * dx + dy * dy) <= ((int32_t)TOUCH_R * TOUCH_R);
}

static void disc_size_anim(void *obj, int32_t value)
{
    lv_obj_set_size((lv_obj_t *)obj, value, value);
}

static void rebound_start(lv_anim_t *finished)
{
    (void)finished;

    lv_anim_t grow;
    lv_anim_init(&grow);
    lv_anim_set_var(&grow, s_disc);
    lv_anim_set_exec_cb(&grow, disc_size_anim);
    lv_anim_set_values(&grow, DISC_PRESSED_D, DISC_D);
    lv_anim_set_time(&grow, REBOUND_MS);
    // Overshoot is what makes it read as a button springing back rather than a shape resizing.
    lv_anim_set_path_cb(&grow, lv_anim_path_overshoot);
    lv_anim_start(&grow);
}

// The mute transition lives in the container, not in the glyph (§4.6). The icon swaps instantly to
// the real Material _off form and the circle around it does the moving — which is why the icon
// cannot shrink with it: a font glyph is a fixed bitmap with no runtime scaling in v8.
static void play_toggle_feedback(void)
{
    lv_anim_t shrink;
    lv_anim_init(&shrink);
    lv_anim_set_var(&shrink, s_disc);
    lv_anim_set_exec_cb(&shrink, disc_size_anim);
    lv_anim_set_values(&shrink, DISC_D, DISC_PRESSED_D);
    lv_anim_set_time(&shrink, SHRINK_MS);
    lv_anim_set_path_cb(&shrink, lv_anim_path_ease_out);
    // A plain one-shot animation's ready_cb does fire. §4.7's warning is specifically about
    // LV_ANIM_REPEAT_INFINITE with playback, where it does not — hence no repeat here.
    lv_anim_set_ready_cb(&shrink, rebound_start);
    lv_anim_start(&shrink);
}

static void apply_mute_appearance(void)
{
    lv_label_set_text(s_icon, s_muted ? AURIS_ICON_MIC_OFF : AURIS_ICON_MIC);
    lv_obj_set_style_text_color(s_icon, s_muted ? COLOR_ACCENT : COLOR_ON_SURFACE, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(s_disc, s_muted ? LV_OPA_COVER : LV_OPA_TRANSP, LV_PART_MAIN);
}

// Press / move / release, discriminated by distance rather than by LVGL's click semantics.
//
// Hold is detected but deliberately does NOT cancel the toggle. LVGL's long-press threshold is
// 400 ms, which a deliberate press easily exceeds, so treating a hold as "not a tap" would make
// the button fail for anyone pressing carefully. Long-press has no assigned function yet (§5.2);
// when it gets one, this is where it takes the release away from the toggle.
static void touch_event_cb(lv_event_t *e)
{
    const lv_event_code_t code = lv_event_get_code(e);
    lv_indev_t *indev = lv_indev_get_act();

    switch (code)
    {
    case LV_EVENT_HIT_TEST:
        hit_test_cb(e);
        break;

    case LV_EVENT_PRESSED:
        s_press_moved = false;
        if (indev != NULL)
        {
            lv_indev_get_point(indev, &s_press_origin);
        }
        break;

    case LV_EVENT_PRESSING:
        if (!s_press_moved && indev != NULL)
        {
            lv_point_t p;
            lv_indev_get_point(indev, &p);
            const int32_t dx = p.x - s_press_origin.x;
            const int32_t dy = p.y - s_press_origin.y;
            const int32_t limit = (int32_t)input_tunables()->move_cancel_px;
            if ((dx * dx + dy * dy) > (limit * limit))
            {
                // From here the press belongs to whatever gesture the movement turns out to be.
                // Nothing consumes that yet; the point is that it is no longer a mute tap.
                s_press_moved = true;
            }
        }
        break;

    case LV_EVENT_RELEASED:
        if (!s_press_moved && s_controllable)
        {
            // A toggle is a discrete change, so the bracket opens and closes around one value
            // rather than spanning a drag (§5.2, src/Auris.Service/CLAUDE.md §16.3).
            s_muted = !s_muted;
            apply_mute_appearance();
            play_toggle_feedback();

            emit(POD_INTENT_CHANGE_START, 0);
            emit(POD_INTENT_MUTE_DELTA, s_muted ? 1u : 0u);
            emit(POD_INTENT_CHANGE_END, 0);
        }
        break;

    default:
        break;
    }
}

// ---------------------------------------------------------------------------------------------
// Volume arc
// ---------------------------------------------------------------------------------------------

// Set the arc to wherever the finger actually is, on the press itself.
//
// This is the fix for the one-step-at-a-time behaviour: lv_arc.c limits how fast its value may
// move (chg_rate * elapsed / 1000, lines 526-541) and it starts that clock at the moment dragging
// begins, so the first PRESSING event is allowed a movement of about zero and the knob then creeps
// toward the finger. Setting the value here, before the widget's own tracking has anything to
// track, means its last_angle is already the finger's angle and the limiter has no gap to close.
// Returns false if the press should be refused outright — see the dead-gap handling below.
static bool arc_jump_to_point(lv_obj_t *arc)
{
    lv_indev_t *indev = lv_indev_get_act();
    if (indev == NULL)
    {
        return false;
    }

    lv_point_t p;
    lv_indev_get_point(indev, &p);

    lv_area_t coords;
    lv_obj_get_coords(arc, &coords);
    const lv_coord_t cx = (coords.x1 + coords.x2) / 2;
    const lv_coord_t cy = (coords.y1 + coords.y2) / 2;

    const lv_coord_t dx = p.x - cx;
    const lv_coord_t dy = p.y - cy;
    if (dx == 0 && dy == 0)
    {
        return false;
    }

    // Same decomposition lv_arc.c uses, so the two agree about where zero is.
    int16_t angle = (int16_t)lv_atan2(dy, dx);
    angle = (int16_t)(angle - ARC_ROTATION - ARC_BG_START);
    while (angle < 0)
    {
        angle = (int16_t)(angle + 360);
    }

    if (angle > ARC_RANGE_DEG)
    {
        // The press is in the 90 deg dead gap at the bottom of the ring. Close to either end it
        // is a near miss and clamps to that end; deeper in, it is refused outright.
        //
        // Refusing matters more than it looks. Snapping anything in the gap to the nearer end
        // means a tap at the very bottom of the panel — right where the link indicator sits, and
        // exactly the sort of place a thumb lands by accident — sets the volume to 0 or to
        // MAXIMUM. That is the one mistake on this screen a user would actually mind.
        const int16_t tolerance = (int16_t)input_tunables()->arc_gap_tolerance_deg;
        const int16_t past_end = (int16_t)(angle - ARC_RANGE_DEG);
        const int16_t before_start = (int16_t)(360 - angle);
        if (past_end <= tolerance)
        {
            angle = ARC_RANGE_DEG;
        }
        else if (before_start <= tolerance)
        {
            angle = 0;
        }
        else
        {
            return false;
        }
    }

    lv_arc_set_value(arc, lv_map(angle, 0, ARC_RANGE_DEG, 0, ARC_MAX));
    return true;
}

// Everything outside the mute circle belongs to the slider — the whole annulus from the mute
// button's edge to the rim of the panel, not just the pixels the track is painted on.
//
// Without this the reachable area is the arc's own rectangle plus whatever ext_click_area it was
// given, which leaves taps that land a little off the track doing nothing at all. With it the
// division of the screen is the one a user would describe: the middle is the button, the ring
// around it is the slider, and there is no third thing to miss into.
//
// The corners of the square fall outside the physical circle and are unreachable by a finger, so
// accepting them costs nothing (§4.5).
static void arc_hit_test_cb(lv_event_t *e)
{
    lv_hit_test_info_t *info = lv_event_get_hit_test_info(e);

    lv_area_t coords;
    lv_obj_get_coords(lv_event_get_target(e), &coords);

    const int32_t cx = (coords.x1 + coords.x2) / 2;
    const int32_t cy = (coords.y1 + coords.y2) / 2;
    const int32_t dx = info->point->x - cx;
    const int32_t dy = info->point->y - cy;

    info->res = (dx * dx + dy * dy) > ((int32_t)TOUCH_R * TOUCH_R);
}

static void arc_event_cb(lv_event_t *e)
{
    lv_obj_t *arc = lv_event_get_target(e);

    switch (lv_event_get_code(e))
    {
    case LV_EVENT_HIT_TEST:
        arc_hit_test_cb(e);
        break;

    case LV_EVENT_PRESSED:
        s_arc_bracket = false;
        if (!s_controllable || !arc_jump_to_point(arc))
        {
            break;
        }
        s_arc_bracket = true;
        s_volume_pct = (uint16_t)lv_arc_get_value(arc);
        emit(POD_INTENT_CHANGE_START, 0);
        emit(POD_INTENT_VOLUME_DELTA, (uint16_t)(s_volume_pct * BP_PER_PERCENT));
        break;

    case LV_EVENT_VALUE_CHANGED:
        // Gated on the bracket, not on controllability: a press refused at the start must stay
        // refused for the whole gesture, even if the Pod becomes controllable halfway through it.
        if (!s_arc_bracket)
        {
            break;
        }
        s_volume_pct = (uint16_t)lv_arc_get_value(arc);
        emit(POD_INTENT_VOLUME_DELTA, (uint16_t)(s_volume_pct * BP_PER_PERCENT));
        break;

    case LV_EVENT_RELEASED:
    case LV_EVENT_PRESS_LOST:
        if (s_arc_bracket)
        {
            emit(POD_INTENT_CHANGE_END, 0);
            s_arc_bracket = false;
        }
        break;

    default:
        break;
    }
}

// ---------------------------------------------------------------------------------------------
// Which view the state calls for
// ---------------------------------------------------------------------------------------------

// Order is priority, and it is not arbitrary: a link fault makes every other distinction moot,
// because nothing downstream of it has been heard from. Only then does it matter whether the Pod
// was told anything, and only then what it was told.
//
// WAITING_HANDSHAKE and SERVICE_UNAVAILABLE deliberately share one view. They are genuinely
// different inside the firmware — never introduced versus introduced and then gone quiet — and the
// dev-tools panel (§4.9) exists to tell them apart. To the person holding the Pod they are one
// situation with one remedy: go and look at the PC.
static view_t decide_view(const pod_render_state_event_t *s)
{
    switch ((pod_link_state_t)s->link_state)
    {
    case POD_LINK_WAITING_HANDSHAKE:
    case POD_LINK_SERVICE_UNAVAILABLE:
        return VIEW_NO_SERVICE;
    case POD_LINK_REJECTED:
        // Today a rejected handshake means the version check failed (root CLAUDE.md §5.6's
        // exact-match policy), which is a firmware mismatch by definition.
        return VIEW_BAD_FIRMWARE;
    default:
        break;
    }

    // Link healthy, values not trusted. Checked before the flags because §2.8's whole point is
    // that this state looks perfectly healthy from every other angle.
    if ((pod_sync_state_t)s->sync_state == POD_SYNC_UNANSWERED)
    {
        return VIEW_UNANSWERED;
    }

    // "Not told yet" is not the same as "told you are orphaned" — both carry flags == 0, which is
    // why flags_known is carried across from Core 0 at all (§4.9). It resolves in about a
    // millisecond, and showing the waiting view for that millisecond is honest.
    if (!s->flags_known || (s->flags & AURIS_STATE_SYNC_FLAGS_PAIRED) == 0u)
    {
        return VIEW_NO_PAIRING;
    }
    if ((s->flags & AURIS_STATE_SYNC_FLAGS_AUDIO_AVAILABLE) == 0u)
    {
        return VIEW_NO_ENDPOINT;
    }

    return VIEW_CONTROLS;
}

// Placeholder strings. They are compiled in, which §9.3 accepts — a new language is a firmware
// release either way — but they are not localised yet and pod_settings' language_id has nothing
// to select between.
static void status_content(view_t view, const char **icon, const char **text, lv_color_t *color)
{
    switch (view)
    {
    case VIEW_NO_SERVICE:
        *icon = AURIS_ICON_NO_SERVICE;
        *text = "No service";
        *color = STATUS_ERROR;
        break;
    case VIEW_BAD_FIRMWARE:
        *icon = AURIS_ICON_BAD_FIRMWARE;
        *text = "Update firmware";
        *color = STATUS_ERROR;
        break;
    case VIEW_NO_ENDPOINT:
        *icon = AURIS_ICON_NO_ENDPOINT;
        *text = "No audio device";
        *color = STATUS_WARNING;
        break;
    case VIEW_NO_PAIRING:
    default:
        *icon = AURIS_ICON_NO_PAIRING;
        *text = "Not paired";
        *color = STATUS_NEUTRAL;
        break;
    }
}

static void show_view(view_t view)
{
    const bool controls = (view == VIEW_CONTROLS);
    const bool spinner = (view == VIEW_UNANSWERED);

    lv_obj_t *const control_parts[] = {s_arc, s_disc, s_touch, s_link_ok};
    for (unsigned i = 0; i < sizeof(control_parts) / sizeof(control_parts[0]); i++)
    {
        if (controls)
        {
            lv_obj_clear_flag(control_parts[i], LV_OBJ_FLAG_HIDDEN);
        }
        else
        {
            lv_obj_add_flag(control_parts[i], LV_OBJ_FLAG_HIDDEN);
        }
    }

    if (controls)
    {
        lv_obj_add_flag(s_status, LV_OBJ_FLAG_HIDDEN);
        return;
    }

    lv_obj_clear_flag(s_status, LV_OBJ_FLAG_HIDDEN);

    if (spinner)
    {
        // No asset: lv_spinner is an arc drawn at runtime. It straddles two of the partial-flush
        // bands, so expect an occasional tear at that one boundary — known in advance, cosmetic,
        // and not a bug to re-investigate (§4.5).
        lv_obj_clear_flag(s_spinner, LV_OBJ_FLAG_HIDDEN);
        lv_obj_add_flag(s_status_icon, LV_OBJ_FLAG_HIDDEN);
        lv_label_set_text(s_status_text, "Not responding");
        lv_obj_set_style_text_color(s_status_text, STATUS_NEUTRAL, LV_PART_MAIN);
        return;
    }

    lv_obj_add_flag(s_spinner, LV_OBJ_FLAG_HIDDEN);
    lv_obj_clear_flag(s_status_icon, LV_OBJ_FLAG_HIDDEN);

    const char *icon = NULL;
    const char *text = NULL;
    lv_color_t color = STATUS_NEUTRAL;
    status_content(view, &icon, &text, &color);

    lv_label_set_text(s_status_icon, icon);
    lv_obj_set_style_text_color(s_status_icon, color, LV_PART_MAIN);
    lv_label_set_text(s_status_text, text);
    lv_obj_set_style_text_color(s_status_text, color, LV_PART_MAIN);
}

// §2.8: while Unanswered, a touch anywhere fires ONE ResyncRequest and never a bracket — there is
// nothing to edit from. The target is the whole status container rather than the spinner, so the
// user does not have to hit a 116 px circle to ask the question.
static void status_event_cb(lv_event_t *e)
{
    if (lv_event_get_code(e) == LV_EVENT_CLICKED && s_view == VIEW_UNANSWERED)
    {
        emit(POD_INTENT_RESYNC_REQUEST, 0);
    }
}

// ---------------------------------------------------------------------------------------------

void main_screen_show(void)
{
    lv_obj_t *screen = lv_scr_act();
    lv_obj_set_style_bg_color(screen, lv_color_black(), LV_PART_MAIN);
    lv_obj_set_style_bg_opa(screen, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_clear_flag(screen, LV_OBJ_FLAG_SCROLLABLE);

    // Child order IS z-order, and it is load-bearing: the touch area must be created last so it
    // sits above the arc, because the fall-through that gives the corners to the slider only
    // happens in that direction.
    s_arc = lv_arc_create(screen);
    lv_obj_set_size(s_arc, ARC_OUTER_D, ARC_OUTER_D);
    lv_obj_center(s_arc);
    lv_arc_set_rotation(s_arc, ARC_ROTATION);
    lv_arc_set_bg_angles(s_arc, ARC_BG_START, ARC_BG_END);
    lv_arc_set_range(s_arc, 0, ARC_MAX);
    lv_obj_set_style_arc_width(s_arc, ARC_WIDTH, LV_PART_MAIN);
    lv_obj_set_style_arc_width(s_arc, ARC_WIDTH, LV_PART_INDICATOR);
    lv_obj_set_style_arc_color(s_arc, COLOR_ARC_TRACK, LV_PART_MAIN);
    lv_obj_set_style_arc_color(s_arc, COLOR_ACCENT, LV_PART_INDICATOR);
    lv_obj_remove_style(s_arc, NULL, LV_PART_KNOB);
    // The default 720 deg/s smooths a fast drag into visible lag over a 270 deg sweep. Raised far
    // enough that the limiter stops being felt, while still catching the jump the limiter is
    // actually there for — a finger crossing the dead gap at the bottom.
    lv_arc_set_change_rate(s_arc, input_tunables()->arc_change_rate);
    // Extends the arc's clickable rectangle past its 452 px bounds to cover the whole 466 px
    // panel, so the annulus hit test above is actually offered the presses near the rim. The
    // widget's own constructor sets this to LV_DPI_DEF/10, which is a different intention.
    lv_obj_set_ext_click_area(s_arc, (CO5300_WIDTH - ARC_OUTER_D) / 2 + 4);
    lv_obj_add_flag(s_arc, LV_OBJ_FLAG_ADV_HITTEST);
    lv_obj_add_event_cb(s_arc, arc_event_cb, LV_EVENT_ALL, NULL);

    // Not redundant, and not cosmetic. The constructor leaves value == VALUE_UNSET with indicator
    // angles of 135..270 left over from LVGL's default look, and value_update() returns early
    // while the value is unset — so an arc that is never explicitly set draws those defaults,
    // which under our 135 deg rotation is a filled right-hand half. Setting it here means the
    // widget is never in a state nobody chose.
    lv_arc_set_value(s_arc, 0);

    s_disc = lv_obj_create(screen);
    lv_obj_set_size(s_disc, DISC_D, DISC_D);
    lv_obj_center(s_disc);
    lv_obj_set_style_radius(s_disc, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(s_disc, COLOR_SURFACE, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(s_disc, LV_OPA_TRANSP, LV_PART_MAIN);
    lv_obj_set_style_border_width(s_disc, 0, LV_PART_MAIN);
    lv_obj_clear_flag(s_disc, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_SCROLLABLE);

    s_icon = lv_label_create(s_disc);
    lv_obj_set_style_text_font(s_icon, &auris_icons_128, LV_PART_MAIN);
    lv_obj_center(s_icon);
    lv_obj_clear_flag(s_icon, LV_OBJ_FLAG_CLICKABLE);

    s_touch = lv_obj_create(screen);
    lv_obj_set_size(s_touch, TOUCH_D, TOUCH_D);
    lv_obj_center(s_touch);
    lv_obj_set_style_bg_opa(s_touch, LV_OPA_TRANSP, LV_PART_MAIN);
    lv_obj_set_style_border_width(s_touch, 0, LV_PART_MAIN);
    lv_obj_clear_flag(s_touch, LV_OBJ_FLAG_SCROLLABLE);
    lv_obj_add_flag(s_touch, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_ADV_HITTEST);
    lv_obj_add_event_cb(s_touch, touch_event_cb, LV_EVENT_ALL, NULL);

    // Confirmation, not information: it is visible exactly when the controls are, because every
    // degradation replaces the whole screen. So it has no amber or red variant and never will —
    // auris_icons_32 is one glyph in one colour (§4.5).
    s_link_ok = lv_label_create(screen);
    lv_label_set_text(s_link_ok, AURIS_ICON_LINK_OK);
    lv_obj_set_style_text_font(s_link_ok, &auris_icons_32, LV_PART_MAIN);
    lv_obj_set_style_text_color(s_link_ok, STATUS_OK, LV_PART_MAIN);
    lv_obj_align(s_link_ok, LV_ALIGN_CENTER, 0, ARC_INNER_R - 30);
    lv_obj_clear_flag(s_link_ok, LV_OBJ_FLAG_CLICKABLE);

    // Full-screen, so a resync tap lands anywhere (§2.8). It is hidden whenever the controls are
    // up, which is what keeps it from swallowing their touches.
    s_status = lv_obj_create(screen);
    lv_obj_set_size(s_status, CO5300_WIDTH, CO5300_HEIGHT);
    lv_obj_center(s_status);
    lv_obj_set_style_bg_opa(s_status, LV_OPA_TRANSP, LV_PART_MAIN);
    lv_obj_set_style_border_width(s_status, 0, LV_PART_MAIN);
    lv_obj_clear_flag(s_status, LV_OBJ_FLAG_SCROLLABLE);
    lv_obj_add_flag(s_status, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_add_event_cb(s_status, status_event_cb, LV_EVENT_CLICKED, NULL);

    s_status_icon = lv_label_create(s_status);
    lv_obj_set_style_text_font(s_status_icon, &auris_icons_128, LV_PART_MAIN);
    lv_obj_align(s_status_icon, LV_ALIGN_CENTER, 0, -30);
    lv_obj_clear_flag(s_status_icon, LV_OBJ_FLAG_CLICKABLE);

    s_spinner = lv_spinner_create(s_status, 1000, 60);
    lv_obj_set_size(s_spinner, SPINNER_D, SPINNER_D);
    lv_obj_align(s_spinner, LV_ALIGN_CENTER, 0, -30);
    lv_obj_set_style_arc_color(s_spinner, COLOR_ARC_TRACK, LV_PART_MAIN);
    lv_obj_set_style_arc_color(s_spinner, STATUS_NEUTRAL, LV_PART_INDICATOR);
    lv_obj_clear_flag(s_spinner, LV_OBJ_FLAG_CLICKABLE);

    // 90 px below centre, where the chord is still ~450 px wide — §4.5's warning is about labels
    // pushed near the rim, where usable width collapses to 130-150 px.
    s_status_text = lv_label_create(s_status);
    lv_obj_set_style_text_font(s_status_text, &lv_font_montserrat_24, LV_PART_MAIN);
    lv_obj_align(s_status_text, LV_ALIGN_CENTER, 0, 90);
    lv_obj_clear_flag(s_status_text, LV_OBJ_FLAG_CLICKABLE);

    apply_mute_appearance();

    // Boot state is "no Service has spoken yet", which is a fault view, not the controls. Starting
    // on the controls would show a working-looking slider to a Pod on a phone charger.
    show_view(VIEW_NO_SERVICE);
    s_view = VIEW_NO_SERVICE;
}

void main_screen_apply_state(const pod_render_state_event_t *snapshot)
{
    s_controllable = snapshot->controllable != 0u;

    const view_t view = decide_view(snapshot);
    if (view != s_view || !s_view_valid)
    {
        s_view = view;
        s_view_valid = true;
        show_view(view);
    }

    if (view != VIEW_CONTROLS)
    {
        // Nothing to mirror onto hidden widgets, and updating them would invalidate areas that
        // are not on screen.
        return;
    }

    // Adopt on a NEW confirmation, never on every tick. This is ipc/events.h's stated contract for
    // confirm_seq, and §2.8's rule that between ChangeEnd and the answer the control stays exactly
    // where the user left it.
    //
    // Adopting the snapshot each tick instead produced precisely the flick §2.8 predicted: the
    // first tick after release wrote the still-old confirmed value over the user's provisional
    // one, and the resync a moment later jumped it forward again. The snapshot always carries
    // volume and mute, so "there is something to read" is not the same as "there is something new
    // to believe" — only the sequence number distinguishes them.
    //
    // Core 0 already drops volume/mute from a StateSync that lands mid-bracket and applies only
    // its flags, without bumping the sequence (§2.7, pod_state_apply_sync_flags_only), so a
    // confirmation cannot arrive to fight a gesture in progress.
    if (snapshot->confirm_seq == s_adopted_seq)
    {
        return;
    }

    // A finger is down: hold the adoption rather than consume it. Leaving s_adopted_seq alone is
    // the point — the confirmation is still owed and will be taken at the next tick after release,
    // whereas marking it adopted here would discard it silently.
    if (lv_obj_has_state(s_touch, LV_STATE_PRESSED) || lv_obj_has_state(s_arc, LV_STATE_PRESSED))
    {
        return;
    }

    s_adopted_seq = snapshot->confirm_seq;

    s_volume_pct = (uint16_t)(snapshot->volume / BP_PER_PERCENT);
    lv_arc_set_value(s_arc, s_volume_pct);

    const bool muted = snapshot->muted != 0u;
    if (muted != s_muted)
    {
        s_muted = muted;
        apply_mute_appearance();
    }
}
