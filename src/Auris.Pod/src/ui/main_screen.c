#include "ui/main_screen.h"

#include <string.h>

#include "lvgl.h"

#include "auris_protocol.h" // AURIS_VOLUME_FULL_SCALE — the wire's volume scale, not a UI choice
#include "display/co5300.h"
#include "ipc/rings.h"
#include "pod_settings.h" // the touch lock's hold times
#include "pod_state.h" // pod_link_state_t — the snapshot carries it as a plain uint8_t
#include "ui/auris_icons.h"
#include "ui/i18n.h"
#include "ui/input_tunables.h"
#include "ui/lv_port.h"
#include "ui/palette.h"
#include "ui/settings_panel.h"
#include "ui/status_layout.h"
#include "ui/text_wrap.h"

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
// Three diameters, not two, because the fill's opacity and the disc's size are read by the eye as
// one quantity. A disc losing contrast reads as a disc receding, so a fade-out during a grow very
// nearly cancels itself — which is what made the return to transparent look like a second shrink.
//
// The compensation costs nothing, and that is the whole argument for it: at LV_OPA_TRANSP there is
// no circle on the panel, so its diameter is unobservable and free to be anything. Spending it on
// travel gives the movement its largest amplitude exactly where the opacity is lowest and the
// motion hardest to see. Only the solid diameter is ever seen at rest, and it does not change.
//
//   DISC_PRESSED_D   transient — the halfway pose, under the finger
//   DISC_D           solid, at rest — the muted circle, the only resting size anyone can see
//   DISC_TRANSP_D    transparent, at rest — invisible, so this is free amplitude
//
// The transparent step is TWICE the pressed step, not a mirror of it — deliberately lopsided, for
// the reason above: this is the end that has to carry a movement nobody can see properly, so it is
// the end that gets the amplitude. It is still derived from the pressed step rather than written
// out, so retuning one retunes all three.
#define DISC_D 220
#define DISC_PRESSED_D 200 // ~9% smaller; at 326 ppi "a few pixels" would not register at all
// AURIS_ICON_MIC_OFF's optical centring is NOT corrected here, though it did briefly live in this
// file while the value was being judged on the panel. Its box has to contain the slash, so centring
// the box leaves the microphone itself left of where plain AURIS_ICON_MIC draws it, and the two
// alternate in place — the difference reads as the icon jumping sideways on every toggle. That is a
// property of the glyph rather than of this screen, so it is now +2 px inside the font's own
// metrics (tools/icon-gen/icons.json, "nudge_x", applied by --patch-metrics). Any other screen that
// draws the glyph gets it for free, and nothing here has to know.
#define DISC_STEP_D (DISC_D - DISC_PRESSED_D)
#define DISC_TRANSP_D (DISC_D + (2 * DISC_STEP_D))

// The tap-versus-drag threshold, the arc's dead-gap tolerance and its slew rate all live in
// ui/input_tunables.h. They are calibration rather than layout: the geometry above is fixed by the
// panel, those are fixed by fingers.
//
// The threshold is why LVGL's own LV_EVENT_CLICKED is not usable for the mute area: it fires
// whenever the release lands on the same object, which a downward swipe starting in the middle of
// a 376 px button does. It is also the hook the settings swipe-down will attach to (docs/pod/05-touch-interaction.md §5.2).

// One duration for both halves, because the two halves are the same movement in opposite
// directions: the finger going down and the finger coming up. Two different numbers would make a
// cancelled press look unlike the press that started it.
#define TOGGLE_ANIM_MS 150

// The appearing direction gets 50 ms more — for BOTH properties, so the size and the fill stay
// locked to each other inside the leg even though the two directions no longer match.
//
// It is the half that has the least to show. Its fill spends the early part of the ramp under the
// visibility floor described below, and whatever is left has to survive the frame rate: a leg is
// only ever as smooth as the number of times the animation timer steps it, and at
// LV_DISP_DEF_REFR_PERIOD that is single digits. A longer leg buys steps, which is the one thing
// no choice of curve can. The disappearing half needs none of this and keeps 150 ms.
#define TOGGLE_APPEAR_MS (TOGGLE_ANIM_MS + 50)

// Both fades run the whole leg, like the size. What differs between the two directions is only the
// curve, and that difference is forced by the palette rather than chosen for effect.
//
// The fill is COLOR_SURFACE on a true black panel, so the disc renders at about 42 x alpha/255:
// roughly the bottom half of the ramp to LV_OPA_50 is black on black, below anything an eye can
// pick out. Going down that costs nothing — the growth finishes while the disc is still solid, and
// the fade crosses the floor afterwards, which is why lv_anim_path_ease_in reads correctly. Coming
// up it is decisive: a fade that reaches the floor late makes the disc *appear* already shrunk, and
// there is nothing left to watch. lv_anim_path_ease_out clears the floor at about a fifth of the
// leg, with the size only ~13% through its travel, so the disc arrives near its largest.
//
// A shorter fade-in was tried and reverted: at a third of the leg it put the disc on screen ~7 px
// larger out of 60, which is not worth an asymmetry in something the user asked to be symmetric.
// The curve was doing the work all along, not the duration.

// The palette is ui/palette.h, shared with the settings panel. Short names here only because this
// file predates it and uses them everywhere.
#define COLOR_ACCENT AURIS_COLOR_ACCENT
#define COLOR_ON_SURFACE AURIS_COLOR_ON_SURFACE
#define COLOR_SURFACE AURIS_COLOR_SURFACE
#define COLOR_ARC_TRACK AURIS_COLOR_ARC_TRACK

// Neutral for waiting, amber for recoverable, red for stuck (docs/pod/04-display-rendering.md §4.5).
#define STATUS_NEUTRAL AURIS_STATUS_NEUTRAL
#define STATUS_WARNING AURIS_STATUS_WARNING
#define STATUS_ERROR AURIS_STATUS_ERROR
#define STATUS_OK AURIS_STATUS_OK

#define SPINNER_D 116 // ~1/4 of the panel diameter, per docs/pod/04-display-rendering.md §4.5
#define SPINNER_W 15  // half the default theme's stroke (15 dp, ~31 px at LV_DPI_DEF 326), chosen on the panel

// The two things that live in the arc's 90 deg dead gap at the bottom, stacked: the endpoint's
// name where the link indicator used to be, and the link indicator itself pushed down to the rim.
//
// LINK_MARGIN is clearance from the physical edge to the ink, not padding: auris_icons_32's `link`
// glyph is 26x14, and nothing absorbs an overshoot. The font's line height is now the lock glyph's,
// so the label box is taller than the link's ink; layout_lock_icon allows for the difference.
// At x = +/-13 the panel's own circle reaches y = 465.6 of 466, so every pixel here is real.
//
// Judged on the panel rather than derived: 10 px cleared the rim geometrically but sat too close
// to it to read as deliberate.
#define LINK_MARGIN 18

// The touch lock (docs/pod/05-touch-interaction.md §5.5). When on, its icon joins the link
// indicator and the two are centred together as a pair.
#define LOCK_GAP 8 // between the link glyph and the lock glyph

// The slider's "you may drag now" cue: the whole arc thickens by 6 px, half outward and half inward
// (user, 2026-12-05). Outward it has the 7 px between ARC_OUTER_D and the rim; 3 of them keep the
// outer edge 4 px clear, so anti-aliasing still never touches the rim.
#define ARC_LOCK_EXTRA_W 6
#define ARC_LOCK_EXTRA_OUT (ARC_LOCK_EXTRA_W / 2)
_Static_assert(ARC_OUTER_D / 2 + ARC_LOCK_EXTRA_OUT < CO5300_WIDTH / 2, "a thickened arc stays inside the panel");
#define ARC_LOCK_ANIM_MS 120

// The mute's hold progress: a thin ring just outside the solid disc, filling clockwise from the top
// over the hold time. It clears the muted disc (DISC_D 220) and stays well inside the hit circle.
#define HOLD_RING_D 240
#define HOLD_RING_W 4

// The Pod's name sits at exactly the height the link indicator vacated, so the two swapped places
// rather than one of them moving into new territory. This is the centre of its ONLY line, or of
// its SECOND line when it wraps — see layout_name_label().
#define NAME_Y (ARC_INNER_R - 30) // 172 px below centre

// Width is bounded by the round panel and by the arc track, whichever bites first across the
// label's own vertical span — docs/pod/04-display-rendering.md §4.5's warning that an off-centre label must budget chord width, not
// panel diameter. Montserrat 24's line height puts one line at roughly y 157..187:
//
//   y=187 (bottom): panel chord half-width sqrt(233^2 - 187^2) = 139 — the binding constraint
//   y=157 (top):    the painted track resumes at |x| > 157 (the gap spans |x| < y), chord 172
//
// 264 leaves ~7 px of slack against the tighter of the two. A wrapped first line sits one line
// higher, at roughly y 130..157, where the track's inner edge is at |x| ~ 155 and the mute disc
// (radius <= 120) is already below it — so the same width is safe there too. More than two lines
// would reach the disc, so the wrap stops at two and ellipsizes after that.
#define NAME_W 264

// What the label shows while this Pod has no saved name (docs/service/16-pod-protocol.md §16.7).
#define DEFAULT_POD_NAME "Auris Pod"

// The arc works in percent, not in the protocol's basis points.
//
// A 0..10000 arc would emit a value change for almost every pixel of finger travel, flooding the
// intent ring and the 1 ms Interrupt endpoint with steps no one can perceive — the flood docs/pod/05-touch-interaction.md §5.3 says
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
static lv_obj_t *s_lock_icon;
static lv_obj_t *s_hold_ring;
static lv_obj_t *s_name_label;

// The Pod's own name (docs/service/16-pod-protocol.md §16.7) as last laid out, so the label is re-wrapped only when it changes.
// Empty means "show the default" — both before Service has spoken and when it says there is none.
static char s_name[AURIS_POD_NAME_LENGTH + 1];

// The endpoint this Pod is driving (docs/service/16-pod-protocol.md §16.4), mirrored here so the glyph can be updated only when it
// actually changes. The flow is what selects between the microphone and the speaker glyph pairs —
// before this existed the screen simply assumed a microphone. Its alias is no longer drawn here:
// the label under the arc shows the Pod's own name, and the endpoint's belongs to the settings
// panel (docs/pod/04-display-rendering.md §4.5).
//
// The default is a microphone and it is a fallback, not a belief: it is only ever on screen if
// Service sets Paired without having named the endpoint first, which its own ordering forbids
// (identity before state). Defaulting rather than withholding the controls is deliberate — a
// missed AudioName then costs a wrong glyph for a moment instead of a Pod that can never be used.
static uint8_t s_flow = AURIS_AUDIO_NAME_FLOW_CAPTURE;

static lv_obj_t *s_status;      // replaces the controls entirely; never shown alongside them
static lv_obj_t *s_status_icon;
static lv_obj_t *s_status_text;
static lv_obj_t *s_spinner;

// What the screen is showing. "No controllable state, no controls" (docs/pod/04-display-rendering.md §4.5): whenever there is
// nothing to control the audio controls are not dimmed or left stale, they are REPLACED — which
// opts the user out of producing intent that has no counterpart, at the only place a person can
// be stopped, before the gesture starts.
typedef enum
{
    VIEW_CONTROLS = 0,
    VIEW_NO_SERVICE,
    VIEW_BAD_FIRMWARE,
    VIEW_OUTDATED_PC, // rejected because Service expects an older protocol: update the PC software
    VIEW_NO_PAIRING,
    VIEW_NO_ENDPOINT,
    VIEW_UNANSWERED,
    VIEW_TRANSFER,   // a Bulk transfer holds normal operation off (bulk_transfer.h)
    VIEW_CONNECTING, // handshake accepted, first StateSync not yet in
} view_t;

static view_t s_view = VIEW_CONTROLS;
static bool s_view_valid; // forces the first apply through, whatever s_view happens to equal

// Gated on CONTROLLABLE, not on the link being up: an orphaned Pod, or one whose audio endpoint is
// gone, has no live counterpart for intent and must emit none (docs/pod/02-usb-transport.md §2.7). docs/pod/04-display-rendering.md §4.5 will eventually remove
// the controls entirely in those states; until it does, this is the backstop that keeps a touch
// from producing a bracket nobody is listening to.
static bool s_controllable;

static bool s_muted;          // what is currently DISPLAYED — provisional after a gesture (docs/pod/02-usb-transport.md §2.8)
static uint16_t s_volume_pct; // ditto

// Which confirmation the displayed values came from. 0 is deliberately not a value Core 0 can
// publish (pod_state.c seeds confirm_seq at 1), so the first snapshot after boot always counts as
// new and the widgets are never left showing defaults nobody chose.
static uint32_t s_adopted_seq;
// The same for the one-field updates a mid-bracket sync carries (ipc/events.h volume_seq/muted_seq).
// Both start at 0, as Core 0's counters do, so nothing is adopted before one has moved.
static uint32_t s_adopted_volume_seq;
static uint32_t s_adopted_muted_seq;

// Press tracking for the mute area, and for the full-screen status view.
static bool s_press_moved;
static lv_point_t s_press_origin;

// The press became a downward drag and now belongs to the settings panel (docs/pod/05-touch-interaction.md §5.2): it follows the
// finger until release, and nothing on this screen reacts to that press any more.
static bool s_pulling;
static uint32_t s_press_time; // when the finger went down, for the pull's speed

// The endpoint's alias as last handed to the settings panel, whose bottom shows it (docs/pod/04-display-rendering.md §4.5).
static char s_alias[AURIS_AUDIO_ALIAS_LENGTH + 1];

// Whether the arc gesture in progress actually opened a bracket.
//
// Not bookkeeping for its own sake: a press can legitimately be refused (not controllable, or
// landing in the dead gap below), and LVGL's arc will still track the finger afterwards. Without
// this, those value changes would go out as deltas with no ChangeStart in front of them, breaking
// the invariant that no delta ever appears outside a bracket (docs/pod/02-usb-transport.md §2.7).
static bool s_arc_bracket;

// The touch lock's progress through one press (docs/pod/05-touch-interaction.md §5.5). Each control
// reads its hold time when the press lands, so a setting changed mid-press applies from the next.
typedef enum
{
    HOLD_OFF = 0, // the control is not locked: the press behaves as it always has
    HOLD_WAITING, // finger down and still, hold time not reached
    HOLD_ARMED,   // hold time reached: the next movement (slider) or the release (mute) acts
    HOLD_DROPPED, // the finger moved before the hold time: the press does nothing at all
} hold_t;

static hold_t s_mute_hold;
static hold_t s_arc_hold;
static lv_point_t s_arc_origin;

#ifdef POD_DEV_TOOLS
static bool s_bench_hold; // see main_screen_bench_hold

// GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8). Not counted during a bench
// hold: the benchmark's scripted gestures are not the user's.
static gesture_probe_t s_probe;
#define PROBE(field)          \
    do                        \
    {                         \
        if (!s_bench_hold)    \
        {                     \
            s_probe.field++;  \
        }                     \
    } while (0)

const gesture_probe_t *main_screen_gesture_probe(void)
{
    return &s_probe;
}

void main_screen_gesture_probe_reset(void)
{
    memset(&s_probe, 0, sizeof(s_probe));
}
#else
#define PROBE(field) ((void)0)
#endif

// Pushes one intent, or refuses it when the intent ring is too full (docs/pod/03-multicore.md §3.5).
// A ChangeEnd is always pushed: every other kind leaves a slot free for it (pod_intent_ring_has_room).
// A ChangeStart also needs room for the value that follows it, so a bracket it opens can always be
// given one value and closed; a refused ChangeStart means the gesture sends nothing, which its
// caller must honour. Returns whether the intent was accepted (always, during a bench hold).
static bool emit(pod_intent_kind_t kind, uint16_t value)
{
#ifdef POD_DEV_TOOLS
    // The render benchmark's scripted gestures run the real handlers, so they must stop here:
    // nothing it does may reach Service (docs/pod/06-execution-budget.md §6.6).
    if (s_bench_hold)
    {
        return true;
    }
#endif
    if (kind != POD_INTENT_CHANGE_END && !pod_intent_ring_has_room(kind == POD_INTENT_CHANGE_START ? 2u : 1u))
    {
        return false;
    }
    pod_intent_event_t intent = {.kind = (uint8_t)kind, .value = value};
    return event_ring_push(&g_intent_ring, &intent);
}

// The settings pull, shared by the mute area and the status view — the two surfaces a finger can
// start it from. The arc's annulus is deliberately not one of them: a drag there is the volume.
//
// Called on every move once the press has stopped being a tap. The first call decides: a drag
// whose travel is mostly downward becomes the pull, anything else is left alone for the rest of the
// press, so a sideways or upward slide never opens the panel halfway through.
static void pull_track(const lv_point_t *p, bool first_move)
{
    const lv_coord_t dx = (lv_coord_t)(p->x - s_press_origin.x);
    const lv_coord_t dy = (lv_coord_t)(p->y - s_press_origin.y);

    if (first_move)
    {
        if (dy > 0 && dy >= (dx < 0 ? -dx : dx))
        {
            s_pulling = true;
            settings_panel_pull_begin(dy, s_press_time);
        }
        return;
    }
    if (s_pulling)
    {
        settings_panel_pull_move(dy);
    }
}

// Returns true if the press was a pull, which then consumes the release.
static bool pull_release(void)
{
    if (!s_pulling)
    {
        return false;
    }
    // The release carries where the finger lifted (ft6146.c reports it), which after a slow frame
    // can be well past the last move — and that last stretch is the flick.
    lv_indev_t *indev = lv_indev_get_act();
    if (indev != NULL)
    {
        lv_point_t p;
        lv_indev_get_point(indev, &p);
        pull_track(&p, false);
    }
    s_pulling = false;
    settings_panel_pull_end();
    return true;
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

static void disc_opa_anim(void *obj, int32_t value)
{
    lv_obj_set_style_bg_opa((lv_obj_t *)obj, (lv_opa_t)value, LV_PART_MAIN);
}

// The glyph half of the appearance, separated from the fill because the two now change at
// different moments: the circle starts moving under the finger, the icon only commits on release.
// Four glyphs, two axes: direction from Service, mute from the user. Render is checked rather than
// capture so an unrecognised flow value lands on the microphone default rather than on a speaker.
//
// The accent is applied only to the _off forms, never to a live one (docs/pod/04-display-rendering.md §4.5): a red plain `mic`
// means recording in every audio UI, which is the opposite of what this screen would be saying.
static const char *mute_glyph(void)
{
    if (s_flow == AURIS_AUDIO_NAME_FLOW_RENDER)
    {
        return s_muted ? AURIS_ICON_SPEAKER_OFF : AURIS_ICON_SPEAKER;
    }
    return s_muted ? AURIS_ICON_MIC_OFF : AURIS_ICON_MIC;
}

static void apply_mute_glyph(void)
{
    lv_label_set_text(s_icon, mute_glyph());
    lv_obj_set_style_text_color(s_icon, s_muted ? COLOR_ACCENT : COLOR_ON_SURFACE, LV_PART_MAIN);
}

// Lays the name label out for `name`, or for the default when it is empty. One line sits exactly
// where the label always has; two lines grow it UPWARD, so the second line keeps that position and
// the first moves into the space above it (docs/pod/04-display-rendering.md §4.5). Only ever called on a change, since wrapping
// measures the text several times.
static void layout_name_label(const char *name)
{
    char wrapped[TEXT_WRAP_MAX_OUT];
    const uint8_t lines = text_wrap_two_lines(name[0] != '\0' ? name : DEFAULT_POD_NAME,
                                              &auris_text_24, NAME_W, wrapped);
    lv_label_set_text(s_name_label, wrapped);

    const lv_coord_t line_h = lv_font_get_line_height(&auris_text_24);
    lv_obj_align(s_name_label, LV_ALIGN_CENTER, 0, (lv_coord_t)(NAME_Y - ((lines - 1) * line_h) / 2));
}

// Whatever Service last said this Pod is driving, and what it is called. Cheap to call every tick:
// each half compares before it writes, so a re-publish caused by something else costs two
// comparisons and no invalidation.
//
// The glyph is refreshed through apply_mute_glyph() rather than set here, so a flow arriving
// mid-press still draws the state the disc is currently animating towards — the glyph swap is
// instantaneous and independent of the container animation (docs/pod/04-display-rendering.md §4.6).
static void apply_audio_identity(const pod_render_state_event_t *s)
{
    // Until Service has named the endpoint there is nothing to choose from, so the default flow
    // stands in — see s_flow's declaration for why this is a fallback rather than a fifth view.
    const uint8_t flow = s->audio_identity_known ? s->audio_flow : AURIS_AUDIO_NAME_FLOW_CAPTURE;

    if (flow != s_flow)
    {
        s_flow = flow;
        apply_mute_glyph();
    }

    if (strncmp(s_name, s->pod_name, sizeof(s_name)) != 0)
    {
        // strncpy into a buffer one byte longer than the wire field, zero-filled by it — the
        // terminator is already guaranteed by pod_state_apply_pod_name, and this keeps it so even
        // if that ever stops being true.
        strncpy(s_name, s->pod_name, sizeof(s_name) - 1);
        s_name[sizeof(s_name) - 1] = '\0';
        layout_name_label(s_name);
    }
}

static lv_opa_t settled_opa(void)
{
    return s_muted ? LV_OPA_COVER : LV_OPA_TRANSP;
}

// Where the disc rests for the state it is in. Paired with settled_opa() everywhere, since the two
// resting properties are chosen together and a leg that took one from the state and the other from
// a constant would settle at a size the next press did not start from.
static lv_coord_t settled_d(void)
{
    return s_muted ? DISC_D : DISC_TRANSP_D;
}

// The mute transition lives in the container, not in the glyph (docs/pod/04-display-rendering.md §4.6). The icon swaps to the real
// Material _off form and the circle around it does the moving — which is why the icon cannot shrink
// with it: a font glyph is a fixed bitmap with no runtime scaling in v8.
//
// The transition is two halves of one gesture rather than one canned effect, and which half is
// playing is a property of the finger, not of a timer:
//
//   press    → inward half: full diameter to pressed, fill to LV_OPA_50
//   hold     → nothing; it rests at the halfway pose for as long as the finger stays down
//   release  → outward half: back to full diameter, fill to whatever the new state calls for
//   drag     → the same outward half, back to the state it started in — the press is abandoned
//
// So "muted" and "unmuted" are not two different animations. They are the same movement ending at
// a different opacity, which is also why an abandoned press is indistinguishable in shape from a
// completed one: only the destination differs.
typedef enum
{
    PRESS_ANIM_IDLE = 0, // settled, nothing running
    PRESS_ANIM_IN,       // inward half running
    PRESS_ANIM_HELD,     // inward half finished, finger still down
    PRESS_ANIM_OUT,      // outward half running
} press_anim_t;

static press_anim_t s_press_anim;

// A release (or a drag) that arrives while the inward half is still running. The user's rule is
// that the halves never overlap or get cut short — a fast tap plays both in full rather than
// snapping back from wherever the shrink had got to — so the end is remembered here and consumed
// by the inward half's own ready_cb.
static bool s_end_pending;
static bool s_end_commits; // that pending end was a real toggle, not an abandoned press

static void press_anim_finish(bool commit);
static void press_anim_out_done(lv_anim_t *finished);

static void press_anim_in_done(lv_anim_t *finished)
{
    (void)finished;

    if (s_end_pending)
    {
        s_end_pending = false;
        s_press_anim = PRESS_ANIM_HELD; // so finish() runs rather than queueing itself again
        press_anim_finish(s_end_commits);
        return;
    }

    s_press_anim = PRESS_ANIM_HELD;
}

// Both halves are started the same way, with the size and the fill as a pair on one duration: the
// fill reaches LV_OPA_50 exactly when the circle reaches its smallest, and its destination exactly
// when the circle is back at full size. Animating only the size — setting the opacity outright, as
// this did originally — is what made the transition read as one-directional: the colour was already
// at its destination before the circle had begun to move.
static void press_anim_leg(lv_coord_t d_from, lv_coord_t d_to, lv_opa_t o_from, lv_opa_t o_to,
                           lv_anim_ready_cb_t ready_cb)
{
    // One duration for the whole leg, taken once and used by both properties — the size and the
    // fill are one movement, and the moment they are given separate durations they stop landing
    // together at the two poses the whole design is anchored on.
    const bool appearing = (o_to > o_from);
    const uint32_t leg_ms = appearing ? TOGGLE_APPEAR_MS : TOGGLE_ANIM_MS;

    lv_anim_t size;
    lv_anim_init(&size);
    lv_anim_set_var(&size, s_disc);
    lv_anim_set_exec_cb(&size, disc_size_anim);
    lv_anim_set_values(&size, d_from, d_to);
    lv_anim_set_time(&size, leg_ms);
    // ease_in_out on BOTH legs, which is about the seam rather than about taste. The legs are
    // chained, so leg 2 begins from wherever leg 1 stopped — and with ease_out on both, leg 1 ends
    // at almost zero velocity while leg 2 starts at its fastest. That step change in speed is what
    // reads as a stutter on a quick tap, and it is far more visible than the missing frame causing
    // it. Easing that is slow at both ends puts the handover where nothing is moving much anyway.
    lv_anim_set_path_cb(&size, lv_anim_path_ease_in_out);
    // A plain one-shot animation's ready_cb does fire. docs/pod/04-display-rendering.md §4.7's warning is specifically about
    // LV_ANIM_REPEAT_INFINITE with playback, where it does not — hence no repeat here.
    lv_anim_set_ready_cb(&size, ready_cb);
    lv_anim_start(&size);

    lv_anim_t fade;
    lv_anim_init(&fade);
    lv_anim_set_var(&fade, s_disc);
    lv_anim_set_exec_cb(&fade, disc_opa_anim);
    lv_anim_set_values(&fade, o_from, o_to);
    // Same duration as the size, in both directions. Only the curve differs, for the reason given
    // at the top of the file: ease_out clears the visibility floor early so an appearing disc is
    // seen near its largest diameter, ease_in stays above it late so a disappearing one finishes
    // growing before it goes. Never lv_anim_path_overshoot in either direction — overshoot leaves
    // the 0..255 range at both ends and an opacity is an lv_opa_t, so 260 wraps to 4, a lit disc
    // flashing clear.
    lv_anim_set_time(&fade, leg_ms);
    lv_anim_set_path_cb(&fade, appearing ? lv_anim_path_ease_out : lv_anim_path_ease_in);
    lv_anim_start(&fade);
}

static void press_anim_begin(void)
{
    s_end_pending = false;
    s_press_anim = PRESS_ANIM_IN;
    press_anim_leg(settled_d(), DISC_PRESSED_D, settled_opa(), LV_OPA_50, press_anim_in_done);
}

// `commit` says whether the press became a toggle. By the time this runs on the commit path the
// caller has already flipped s_muted and emitted the bracket — intent must not wait on an
// animation — so both paths simply animate towards whatever the state now is. The glyph is the one
// thing that distinguishes them, and it changes here rather than at release, which is what keeps
// an abandoned press from ever showing the icon it was not going to produce.
static void press_anim_finish(bool commit)
{
    if (s_press_anim == PRESS_ANIM_IN)
    {
        s_end_pending = true;
        s_end_commits = commit;
        return;
    }

    if (s_press_anim != PRESS_ANIM_HELD)
    {
        return; // nothing is down: a stray release, or an end already played
    }

    if (commit)
    {
        apply_mute_glyph();
    }

    s_press_anim = PRESS_ANIM_OUT;
    // settled_d()/settled_opa() are read AFTER the glyph commit above, so a toggle returns to the
    // new state's resting pair and an abandoned press to the one it started from — the two cases
    // differ only in where they land, never in how they get there.
    press_anim_leg(DISC_PRESSED_D, settled_d(), LV_OPA_50, settled_opa(), press_anim_out_done);
}

static void press_anim_out_done(lv_anim_t *finished)
{
    (void)finished;
    s_press_anim = PRESS_ANIM_IDLE;
}

// The non-animated form: init, and a mute Service confirms that the user did not just press. It
// cancels any half in flight rather than letting the two fight over the same properties — Service's
// truth wins, and a gesture whose outcome has just been overruled has nothing left to illustrate.
static void apply_mute_appearance(void)
{
    if (s_press_anim != PRESS_ANIM_IDLE)
    {
        lv_anim_del(s_disc, disc_size_anim);
        lv_anim_del(s_disc, disc_opa_anim);
        s_press_anim = PRESS_ANIM_IDLE;
        s_end_pending = false;
    }

    apply_mute_glyph();
    // The size belongs to the resting pair as much as the opacity does, so it is set here on every
    // path — including the untouched one at boot — and not only when a cancelled animation has to
    // be put back. A disc left at the other state's diameter is invisible while unmuted and then
    // wrong the moment it is filled.
    lv_obj_set_size(s_disc, settled_d(), settled_d());
    lv_obj_set_style_bg_opa(s_disc, settled_opa(), LV_PART_MAIN);
}

// The mute's touch lock (docs/pod/05-touch-interaction.md §5.5). The ring fills over the hold time,
// and its own animation's end is what arms the toggle — no timer, no polling. Arming plays the
// press's inward half, which a locked press has held back until now, so from there on the toggle
// looks and behaves exactly as an unlocked one.
static void hold_ring_anim(void *obj, int32_t value)
{
    lv_arc_set_value((lv_obj_t *)obj, (int16_t)value);
}

static void mute_hold_armed(lv_anim_t *finished)
{
    (void)finished;
    lv_obj_add_flag(s_hold_ring, LV_OBJ_FLAG_HIDDEN);
    if (s_mute_hold == HOLD_WAITING)
    {
        s_mute_hold = HOLD_ARMED;
        press_anim_begin();
    }
}

static void mute_hold_begin(uint16_t hold_ms)
{
    s_mute_hold = HOLD_WAITING;
    lv_arc_set_value(s_hold_ring, 0);
    lv_obj_clear_flag(s_hold_ring, LV_OBJ_FLAG_HIDDEN);

    lv_anim_t a;
    lv_anim_init(&a);
    lv_anim_set_var(&a, s_hold_ring);
    lv_anim_set_exec_cb(&a, hold_ring_anim);
    lv_anim_set_values(&a, 0, 360);
    lv_anim_set_time(&a, hold_ms);
    lv_anim_set_path_cb(&a, lv_anim_path_linear); // progress, so it reads as time
    lv_anim_set_ready_cb(&a, mute_hold_armed);
    lv_anim_start(&a);
}

// The press ended or moved before arming: the ring goes and nothing else happens.
static void mute_hold_cancel(void)
{
    if (s_mute_hold == HOLD_WAITING)
    {
        lv_anim_del(s_hold_ring, hold_ring_anim);
        lv_obj_add_flag(s_hold_ring, LV_OBJ_FLAG_HIDDEN);
        s_mute_hold = HOLD_DROPPED;
    }
}

// Press / move / release, discriminated by distance rather than by LVGL's click semantics.
//
// Hold is detected but deliberately does NOT cancel the toggle. LVGL's long-press threshold is
// 400 ms, which a deliberate press easily exceeds, so treating a hold as "not a tap" would make
// the button fail for anyone pressing carefully. With the touch lock on, a hold is instead what the
// toggle requires (docs/pod/05-touch-interaction.md §5.5), and moving past the tap limit still gives the press to the settings pull
// whether or not the hold time was reached.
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
        PROBE(mute_presses);
        s_press_moved = false;
        s_pulling = false;
        s_press_time = lv_port_input_time();
        if (indev != NULL)
        {
            lv_indev_get_point(indev, &s_press_origin);
        }
        s_mute_hold = HOLD_OFF;
        {
            const uint16_t hold_ms = pod_settings_mute_hold_ms();
            if (hold_ms != 0u && !s_controllable)
            {
                // Locked, and nothing to control yet: the press can never become a toggle, even if
                // the Pod becomes controllable before the finger lifts — that would skip the hold.
                s_mute_hold = HOLD_DROPPED;
                break;
            }
            if (hold_ms != 0u)
            {
                // Locked: the inward half waits for the hold (mute_hold_armed).
                mute_hold_begin(hold_ms);
                break;
            }
        }
        if (s_controllable)
        {
            // The inward half belongs to the finger arriving, not to the outcome — at this point
            // nothing has been decided, and the press may yet turn out to be a swipe.
            press_anim_begin();
        }
        break;

    case LV_EVENT_PRESSING:
        if (indev != NULL)
        {
            lv_point_t p;
            lv_indev_get_point(indev, &p);
            if (s_press_moved)
            {
                pull_track(&p, false);
                break;
            }
            const int32_t dx = p.x - s_press_origin.x;
            const int32_t dy = p.y - s_press_origin.y;
            const int32_t limit = (int32_t)input_tunables()->move_cancel_px;
            if ((dx * dx + dy * dy) > (limit * limit))
            {
                // From here the press belongs to whatever gesture the movement turns out to be —
                // the settings pull if it is heading down, nothing otherwise. Either way it is no
                // longer a mute tap.
                s_press_moved = true;
                // The button lets go at the moment it stops being a button, not at release — the
                // swipe carries on over a control that has already returned to where it was.
                mute_hold_cancel();
                press_anim_finish(false);
                pull_track(&p, true);
                PROBE(mute_moved);
                if (s_pulling)
                {
                    PROBE(mute_pulls);
                }
            }
        }
        break;

    case LV_EVENT_RELEASED:
        if (s_press_moved)
        {
            (void)pull_release();
            break; // already given back on the drag
        }
        if (s_mute_hold == HOLD_WAITING)
        {
            // Let go before the hold time: a brush, not a press. Nothing was shown, nothing is sent.
            PROBE(mute_hold_short);
            mute_hold_cancel();
            break;
        }
        if (s_mute_hold == HOLD_DROPPED)
        {
            PROBE(mute_uncontrollable); // dropped at the press, for want of anything to control
            break;
        }
        if (!s_controllable)
        {
            PROBE(mute_uncontrollable);
            press_anim_finish(false);
            break;
        }
        // A toggle is a discrete change, so the bracket opens and closes around one value
        // rather than spanning a drag (docs/pod/05-touch-interaction.md §5.2, docs/service/16-pod-protocol.md §16.3). The intent goes
        // out now, at full speed; only the outward half of the animation is allowed to be late.
        // A ring too full to take the bracket refuses the press like an uncontrollable Pod does.
        if (!emit(POD_INTENT_CHANGE_START, POD_BRACKET_MUTE))
        {
            PROBE(mute_ring_full);
            press_anim_finish(false);
            break;
        }
        PROBE(mute_begun);
        s_muted = !s_muted;
        emit(POD_INTENT_MUTE_DELTA, s_muted ? 1u : 0u);
        emit(POD_INTENT_CHANGE_END, 0);

        press_anim_finish(true);
        break;

    case LV_EVENT_PRESS_LOST:
        // The finger left the button without a release LVGL was willing to call one. Treated as an
        // abandoned press rather than a toggle: nothing was confirmed, so nothing should change.
        PROBE(mute_press_lost);
        mute_hold_cancel();
        if (!s_press_moved)
        {
            s_press_moved = true;
            press_anim_finish(false);
        }
        (void)pull_release();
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
static bool arc_point_value(lv_obj_t *arc, int32_t *out);

static bool arc_jump_to_point(lv_obj_t *arc)
{
    int32_t value;
    if (!arc_point_value(arc, &value))
    {
        return false;
    }
    lv_arc_set_value(arc, (int16_t)value);
    return true;
}

// The value the finger's position means, or false where it means none (the dead gap).
static bool arc_point_value(lv_obj_t *arc, int32_t *out)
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

    *out = lv_map(angle, 0, ARC_RANGE_DEG, 0, ARC_MAX);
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
// accepting them costs nothing (docs/pod/04-display-rendering.md §4.5).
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

// The slider's touch lock (docs/pod/05-touch-interaction.md §5.5). The thickening is started at the
// press with the hold time as its delay, and its start is what arms the slider — so the cue and the
// permission are one event, with no timer of our own. Thickening the whole arc redraws the ring,
// which docs/pod/04-display-rendering.md §4.3 warns about; the user chose it knowing that.
static void arc_width_anim(void *obj, int32_t value)
{
    // An lv_arc grows inward from its box, so growing outward too means a bigger box: half the extra
    // width on each side. The box stays centred (lv_obj_center), so hit tests and angles are unchanged.
    const lv_coord_t out = (lv_coord_t)((value - ARC_WIDTH) * ARC_LOCK_EXTRA_OUT / ARC_LOCK_EXTRA_W);
    lv_obj_set_size((lv_obj_t *)obj, ARC_OUTER_D + 2 * out, ARC_OUTER_D + 2 * out);
    lv_obj_set_style_arc_width((lv_obj_t *)obj, (lv_coord_t)value, LV_PART_MAIN);
    lv_obj_set_style_arc_width((lv_obj_t *)obj, (lv_coord_t)value, LV_PART_INDICATOR);
}

static void arc_hold_armed(lv_anim_t *started)
{
    (void)started;
    if (s_arc_hold == HOLD_WAITING)
    {
        s_arc_hold = HOLD_ARMED;
    }
}

static void arc_width_to(lv_coord_t target, uint32_t delay_ms, lv_anim_start_cb_t start_cb)
{
    lv_anim_del(s_arc, arc_width_anim);
    const lv_coord_t from = lv_obj_get_style_arc_width(s_arc, LV_PART_MAIN);
    if (from == target && start_cb == NULL)
    {
        return;
    }
    lv_anim_t a;
    lv_anim_init(&a);
    lv_anim_set_var(&a, s_arc);
    lv_anim_set_exec_cb(&a, arc_width_anim);
    lv_anim_set_values(&a, from, target);
    lv_anim_set_time(&a, ARC_LOCK_ANIM_MS);
    lv_anim_set_delay(&a, delay_ms);
    lv_anim_set_path_cb(&a, lv_anim_path_ease_out);
    lv_anim_set_start_cb(&a, start_cb);
    lv_anim_start(&a);
}

// Back to the plain arc: whatever the press reached, the next one starts from nothing.
static void arc_hold_end(void)
{
    if (s_arc_hold != HOLD_OFF)
    {
        arc_width_to(ARC_WIDTH, 0, NULL);
        s_arc_hold = HOLD_OFF;
    }
}

// The first movement after arming: the volume jumps to the finger and the bracket opens, as an
// unlocked press does on landing (user, 2026-12-05). Until then nothing has been sent. Returns false
// while the finger is in the dead gap, which leaves the slider armed for the next movement.
static bool arc_hold_begin_drag(lv_obj_t *arc)
{
    if (!s_controllable || !pod_intent_ring_has_room(2))
    {
        // Refused like an unlocked press would be, for the rest of the gesture.
#ifdef POD_DEV_TOOLS
        if (!s_controllable)
        {
            PROBE(arc_uncontrollable);
        }
        else
        {
            PROBE(arc_ring_full);
        }
#endif
        s_arc_hold = HOLD_DROPPED;
        return false;
    }
    if (!arc_jump_to_point(arc))
    {
        return false;
    }
    PROBE(arc_begun);
    s_arc_bracket = true;
    s_volume_pct = (uint16_t)lv_arc_get_value(arc);
    emit(POD_INTENT_CHANGE_START, POD_BRACKET_VOLUME);
    emit(POD_INTENT_VOLUME_DELTA, (uint16_t)(s_volume_pct * BP_PER_PERCENT));
    return true;
}

static void arc_hold_press(lv_obj_t *arc, uint16_t hold_ms)
{
    int32_t unused;
    if (!s_controllable || !arc_point_value(arc, &unused))
    {
        // Refused as an unlocked press would be, judged where the finger landed.
#ifdef POD_DEV_TOOLS
        if (!s_controllable)
        {
            PROBE(arc_uncontrollable);
        }
        else
        {
            PROBE(arc_dead_gap);
        }
#endif
        s_arc_hold = HOLD_DROPPED;
        return;
    }
    lv_indev_t *indev = lv_indev_get_act();
    if (indev != NULL)
    {
        lv_indev_get_point(indev, &s_arc_origin);
    }
    s_arc_hold = HOLD_WAITING;
    arc_width_to(ARC_WIDTH + ARC_LOCK_EXTRA_W, hold_ms, arc_hold_armed);
}

static void arc_hold_pressing(lv_obj_t *arc)
{
    if (s_arc_bracket || (s_arc_hold != HOLD_WAITING && s_arc_hold != HOLD_ARMED))
    {
        return;
    }
    lv_indev_t *indev = lv_indev_get_act();
    if (indev == NULL)
    {
        return;
    }
    lv_point_t p;
    lv_indev_get_point(indev, &p);
    const int32_t dx = p.x - s_arc_origin.x;
    const int32_t dy = p.y - s_arc_origin.y;
    const int32_t limit = (int32_t)input_tunables()->move_cancel_px;
    if ((dx * dx + dy * dy) <= (limit * limit))
    {
        return; // still steady
    }
    if (s_arc_hold == HOLD_WAITING)
    {
        // Moved before the hold time: a brush along the edge, not a press. Nothing for this gesture.
        PROBE(arc_hold_dropped);
        s_arc_hold = HOLD_DROPPED;
        arc_width_to(ARC_WIDTH, 0, NULL);
        return;
    }
    (void)arc_hold_begin_drag(arc);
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
        s_arc_hold = HOLD_OFF;
        PROBE(arc_presses);
        {
            const uint16_t hold_ms = pod_settings_slider_hold_ms();
            if (hold_ms != 0u)
            {
                // Locked: nothing moves and nothing is sent until the hold and the first movement.
                arc_hold_press(arc, hold_ms);
                break;
            }
        }
        // A ring too full to open the bracket refuses the press like an uncontrollable Pod does,
        // checked before the arc jumps so a refused press moves nothing. Core 1 is the ring's only
        // producer, so the room seen here is still there for the two emits below.
        if (!s_controllable || !pod_intent_ring_has_room(2) || !arc_jump_to_point(arc))
        {
#ifdef POD_DEV_TOOLS
            // GESTURE PROBE: which test refused it. The first two have no side effects, so asking
            // again is exact; if both pass, it was the jump.
            if (!s_controllable)
            {
                PROBE(arc_uncontrollable);
            }
            else if (!pod_intent_ring_has_room(2))
            {
                PROBE(arc_ring_full);
            }
            else
            {
                PROBE(arc_dead_gap);
            }
#endif
            break;
        }
        PROBE(arc_begun);
        s_arc_bracket = true;
        s_volume_pct = (uint16_t)lv_arc_get_value(arc);
        emit(POD_INTENT_CHANGE_START, POD_BRACKET_VOLUME);
        emit(POD_INTENT_VOLUME_DELTA, (uint16_t)(s_volume_pct * BP_PER_PERCENT));
        break;

    case LV_EVENT_PRESSING:
        arc_hold_pressing(arc);
        break;

    case LV_EVENT_VALUE_CHANGED:
        // Gated on the bracket, not on controllability: a press refused at the start must stay
        // refused for the whole gesture, even if the Pod becomes controllable halfway through it.
        if (!s_arc_bracket)
        {
            if (s_arc_hold != HOLD_OFF)
            {
                // The widget tracks the finger by itself; a locked press puts it back before the
                // frame is drawn, so a press that sends nothing also shows nothing. lv_arc_set_value
                // also resets the widget's last angle, so the drag it later allows starts clean.
                lv_arc_set_value(arc, (int16_t)s_volume_pct);
            }
            break;
        }
        s_volume_pct = (uint16_t)lv_arc_get_value(arc);
        if (!emit(POD_INTENT_VOLUME_DELTA, (uint16_t)(s_volume_pct * BP_PER_PERCENT)))
        {
            PROBE(deltas_refused);
        }
        break;

    case LV_EVENT_RELEASED:
    case LV_EVENT_PRESS_LOST:
        if (s_arc_bracket)
        {
#ifdef POD_DEV_TOOLS
            if (lv_event_get_code(e) == LV_EVENT_PRESS_LOST)
            {
                PROBE(arc_press_lost);
            }
#endif
            emit(POD_INTENT_CHANGE_END, 0);
            s_arc_bracket = false;
        }
        arc_hold_end();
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
// dev-tools panel (docs/pod/04-display-rendering.md §4.9) exists to tell them apart. To the person holding the Pod they are one
// situation with one remedy: go and look at the PC.
static view_t decide_view(const pod_render_state_event_t *s)
{
    // A suspended bus never reaches here: the Pod is dark until the resume (core1/core1_main.c,
    // docs/pod/02-usb-transport.md §2.10).
    switch ((pod_link_state_t)s->link_state)
    {
    case POD_LINK_WAITING_HANDSHAKE:
    case POD_LINK_SERVICE_UNAVAILABLE:
        return VIEW_NO_SERVICE;
    case POD_LINK_REJECTED:
        // A rejected handshake means the version check failed (docs/root/05-interoperability.md §5.6's
        // exact-match policy); the expected version says which side is behind.
        return s->pc_outdated ? VIEW_OUTDATED_PC : VIEW_BAD_FIRMWARE;
    default:
        break;
    }

    // Ahead of everything a session can say: while a transfer runs nothing is controllable, and the
    // StateSync that follows it decides the rest.
    if (s->transfer_busy)
    {
        return VIEW_TRANSFER;
    }

    // Link healthy, values not trusted. Checked before the flags because docs/pod/02-usb-transport.md §2.8's whole point is
    // that this state looks perfectly healthy from every other angle.
    if ((pod_sync_state_t)s->sync_state == POD_SYNC_UNANSWERED)
    {
        return VIEW_UNANSWERED;
    }

    // "Not told yet" is not the same as "told you are orphaned" — both carry flags == 0, which is
    // why flags_known is carried across from Core 0 at all (docs/pod/04-display-rendering.md §4.9).
    // Not told yet is the rest of the handshake: a spinner until the first StateSync, through the
    // transfer that a Dev-Release Service sends ahead of it (VIEW_TRANSFER above).
    if (!s->flags_known)
    {
        return VIEW_CONNECTING;
    }
    if ((s->flags & AURIS_STATE_SYNC_FLAGS_PAIRED) == 0u)
    {
        return VIEW_NO_PAIRING;
    }
    if ((s->flags & AURIS_STATE_SYNC_FLAGS_AUDIO_AVAILABLE) == 0u)
    {
        return VIEW_NO_ENDPOINT;
    }

    return VIEW_CONTROLS;
}

// Compiled in, one table per language (ui/i18n.c), which docs/pod/09-runtime-tunables.md §9.3 accepts — a new language is a
// firmware release either way. `small` is the same state's 48 px glyph, for the settings panel's
// bottom (docs/pod/04-display-rendering.md §4.11).
static void status_content(view_t view, const char **icon, const char **small, const char **text,
                           lv_color_t *color)
{
    switch (view)
    {
    case VIEW_NO_SERVICE:
        *icon = AURIS_ICON_NO_SERVICE;
        *small = AURIS_ICON_SMALL_NO_SERVICE;
        *text = tr(STR_NO_SERVICE);
        *color = STATUS_ERROR;
        break;
    case VIEW_BAD_FIRMWARE:
        *icon = AURIS_ICON_BAD_FIRMWARE;
        *small = AURIS_ICON_SMALL_BAD_FIRMWARE;
        *text = tr(STR_UPDATE_FIRMWARE);
        *color = STATUS_ERROR;
        break;
    case VIEW_OUTDATED_PC:
        *icon = AURIS_ICON_BAD_FIRMWARE;
        *small = AURIS_ICON_SMALL_BAD_FIRMWARE;
        *text = tr(STR_UPDATE_NEXUS);
        *color = STATUS_ERROR;
        break;
    case VIEW_NO_ENDPOINT:
        *icon = AURIS_ICON_NO_ENDPOINT;
        *small = AURIS_ICON_SMALL_NO_ENDPOINT;
        *text = tr(STR_NO_AUDIO_DEVICE);
        *color = STATUS_WARNING;
        break;
    case VIEW_UNANSWERED:
        // An icon, not a spinner: unlike the two spinner views this one does not end by itself, and
        // the remedy is a tap, not waiting (docs/pod/04-display-rendering.md §4.5).
        *icon = AURIS_ICON_UNANSWERED;
        *small = AURIS_ICON_SMALL_UNANSWERED;
        *text = tr(STR_NOT_RESPONDING);
        *color = STATUS_NEUTRAL;
        break;
    case VIEW_TRANSFER:
        // A spinner too. The panel is closed throughout (main_screen_apply_state), so its glyph is
        // never shown; the unanswered one stands in.
        *icon = NULL;
        *small = AURIS_ICON_SMALL_UNANSWERED;
        *text = tr(STR_CONFIGURING);
        *color = STATUS_NEUTRAL;
        break;
    case VIEW_CONNECTING:
        // A spinner too; the panel can be open over it, and the unanswered glyph stands in.
        *icon = NULL;
        *small = AURIS_ICON_SMALL_UNANSWERED;
        *text = tr(STR_CONNECTING);
        *color = STATUS_NEUTRAL;
        break;
    case VIEW_NO_PAIRING:
    default:
        *icon = AURIS_ICON_NO_PAIRING;
        *small = AURIS_ICON_SMALL_NO_PAIRING;
        *text = tr(STR_NOT_PAIRED);
        *color = STATUS_NEUTRAL;
        break;
    }
}

// The panel's bottom: the endpoint's name when everything works, the state's icon otherwise.
static void update_panel_status(void)
{
    if (s_view == VIEW_CONTROLS)
    {
        settings_panel_set_status(NULL, STATUS_NEUTRAL, s_alias);
        return;
    }
    const char *icon = NULL;
    const char *small = NULL;
    const char *text = NULL;
    lv_color_t color = STATUS_NEUTRAL;
    status_content(s_view, &icon, &small, &text, &color);
    settings_panel_set_status(small, color, s_alias);
}

// How far a glyph's ink sits above the bottom of its label box. LINK_MARGIN measures to the ink,
// but auris_icons_32's line height is its tallest glyph's: the lock (28 px) made it twice the link's
// 14, which left the box no longer the link's ink and lifted the link 6 px. Read from the font, so
// the link keeps its place whatever else the font holds.
static lv_coord_t ink_bottom_gap(const lv_font_t *font, const char *utf8)
{
    lv_font_glyph_dsc_t g;
    if (!lv_font_get_glyph_dsc(font, &g, _lv_txt_encoded_next(utf8, NULL), 0))
    {
        return 0;
    }
    return (lv_coord_t)(font->base_line + g.ofs_y);
}

// The link indicator alone sits centred at the rim; with the lock on, the two glyphs are centred as
// a pair, link first.
static void layout_lock_icon(bool controls)
{
    const lv_coord_t link_y = (lv_coord_t)(-LINK_MARGIN + ink_bottom_gap(&auris_icons_32, AURIS_ICON_LINK_OK));
    if (!controls || pod_settings()->touch_lock_on == 0u)
    {
        lv_obj_add_flag(s_lock_icon, LV_OBJ_FLAG_HIDDEN);
        lv_obj_align(s_link_ok, LV_ALIGN_BOTTOM_MID, 0, link_y);
        return;
    }
    lv_obj_clear_flag(s_lock_icon, LV_OBJ_FLAG_HIDDEN);
    lv_obj_update_layout(s_link_ok);
    lv_obj_update_layout(s_lock_icon);
    const lv_coord_t link_w = lv_obj_get_width(s_link_ok);
    const lv_coord_t pair_w = (lv_coord_t)(link_w + LOCK_GAP + lv_obj_get_width(s_lock_icon));
    lv_obj_align(s_link_ok, LV_ALIGN_BOTTOM_MID, (lv_coord_t)((link_w - pair_w) / 2), link_y);
    // The two boxes share the font's line height, so centring them centres the two glyphs' ink.
    lv_obj_align_to(s_lock_icon, s_link_ok, LV_ALIGN_OUT_RIGHT_MID, LOCK_GAP, 0);
}

void main_screen_refresh_touch_lock(void)
{
    layout_lock_icon(s_view == VIEW_CONTROLS && s_view_valid);
}

static void show_view(view_t view)
{
    const bool controls = (view == VIEW_CONTROLS);
    const bool spinner = (view == VIEW_TRANSFER || view == VIEW_CONNECTING);

    lv_obj_t *const control_parts[] = {s_arc, s_disc, s_touch, s_link_ok, s_name_label};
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
    // The lock icon belongs to the controls too, and only when the lock is on: a fault view has its
    // big central icon and nowhere to put it (user, 2026-12-05).
    layout_lock_icon(controls);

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
        // and not a bug to re-investigate (docs/pod/04-display-rendering.md §4.5).
        lv_obj_clear_flag(s_spinner, LV_OBJ_FLAG_HIDDEN);
        lv_obj_add_flag(s_status_icon, LV_OBJ_FLAG_HIDDEN);
        lv_label_set_text(s_status_text, tr(view == VIEW_TRANSFER ? STR_CONFIGURING : STR_CONNECTING));
        lv_obj_set_style_text_color(s_status_text, STATUS_NEUTRAL, LV_PART_MAIN);
        return;
    }

    lv_obj_add_flag(s_spinner, LV_OBJ_FLAG_HIDDEN);
    lv_obj_clear_flag(s_status_icon, LV_OBJ_FLAG_HIDDEN);

    const char *icon = NULL;
    const char *small = NULL;
    const char *text = NULL;
    lv_color_t color = STATUS_NEUTRAL;
    status_content(view, &icon, &small, &text, &color);

    lv_label_set_text(s_status_icon, icon);
    lv_obj_set_style_text_color(s_status_icon, color, LV_PART_MAIN);
    lv_label_set_text(s_status_text, text);
    lv_obj_set_style_text_color(s_status_text, color, LV_PART_MAIN);
}

// docs/pod/02-usb-transport.md §2.8: while Unanswered, a touch anywhere fires ONE ResyncRequest and never a bracket — there is
// nothing to edit from. The target is the whole status container rather than the spinner, so the
// user does not have to hit a 116 px circle to ask the question.
//
// It is also where the settings pull starts in every fault view: the panel is what lets the user
// change the display or the language while the Pod has nothing to control. A pull is not a tap, so
// it never also asks for a resync.
static void status_event_cb(lv_event_t *e)
{
    lv_indev_t *indev = lv_indev_get_act();
    lv_point_t p = {0, 0};
    if (indev != NULL)
    {
        lv_indev_get_point(indev, &p);
    }

    switch (lv_event_get_code(e))
    {
    case LV_EVENT_PRESSED:
        s_press_moved = false;
        s_pulling = false;
        s_press_time = lv_port_input_time();
        s_press_origin = p;
        break;

    case LV_EVENT_PRESSING:
        // The settings are held off while a transfer runs: no pull.
        if (s_view == VIEW_TRANSFER)
        {
            break;
        }
        if (s_press_moved)
        {
            pull_track(&p, false);
            break;
        }
        {
            const int32_t dx = p.x - s_press_origin.x;
            const int32_t dy = p.y - s_press_origin.y;
            const int32_t limit = (int32_t)input_tunables()->move_cancel_px;
            if ((dx * dx + dy * dy) > (limit * limit))
            {
                s_press_moved = true;
                pull_track(&p, true);
            }
        }
        break;

    case LV_EVENT_RELEASED:
        if (pull_release() || s_press_moved)
        {
            break;
        }
        if (s_view == VIEW_UNANSWERED)
        {
            emit(POD_INTENT_RESYNC_REQUEST, 0);
        }
        else if (s_view == VIEW_NO_SERVICE)
        {
            emit(POD_INTENT_RECONNECT_REQUEST, 0);
        }
        break;

    case LV_EVENT_PRESS_LOST:
        (void)pull_release();
        break;

    default:
        break;
    }
}

// ---------------------------------------------------------------------------------------------

void main_screen_show(void)
{
    lv_obj_t *screen = lv_scr_act();
    lv_obj_set_style_bg_color(screen, AURIS_COLOR_BACKGROUND, LV_PART_MAIN);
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

    // The mute's hold progress (touch lock). Display only, hidden except while a locked press waits.
    s_hold_ring = lv_arc_create(screen);
    lv_obj_set_size(s_hold_ring, HOLD_RING_D, HOLD_RING_D);
    lv_obj_center(s_hold_ring);
    lv_arc_set_rotation(s_hold_ring, 90); // from 6 o'clock, clockwise (user, 2026-12-05)
    lv_arc_set_bg_angles(s_hold_ring, 0, 360);
    lv_arc_set_range(s_hold_ring, 0, 360);
    lv_arc_set_value(s_hold_ring, 0);
    lv_obj_remove_style(s_hold_ring, NULL, LV_PART_KNOB);
    lv_obj_set_style_arc_opa(s_hold_ring, LV_OPA_TRANSP, LV_PART_MAIN);
    lv_obj_set_style_arc_width(s_hold_ring, HOLD_RING_W, LV_PART_INDICATOR);
    lv_obj_set_style_arc_color(s_hold_ring, COLOR_ON_SURFACE, LV_PART_INDICATOR);
    lv_obj_clear_flag(s_hold_ring, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_add_flag(s_hold_ring, LV_OBJ_FLAG_HIDDEN);

    s_touch = lv_obj_create(screen);
    lv_obj_set_size(s_touch, TOUCH_D, TOUCH_D);
    lv_obj_center(s_touch);
    lv_obj_set_style_bg_opa(s_touch, LV_OPA_TRANSP, LV_PART_MAIN);
    lv_obj_set_style_border_width(s_touch, 0, LV_PART_MAIN);
    lv_obj_clear_flag(s_touch, LV_OBJ_FLAG_SCROLLABLE);
    lv_obj_add_flag(s_touch, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_ADV_HITTEST);
    lv_obj_add_event_cb(s_touch, touch_event_cb, LV_EVENT_ALL, NULL);

    // The Pod's own name (docs/service/16-pod-protocol.md §16.7), in the space the link indicator used to occupy. It is the one
    // place on this screen that says anything in words, which is why it gets the widest part of
    // the dead gap while the indicator goes to the rim.
    //
    // Themed, not status-palette: this is part of the operational view and shares a screen with
    // the arc and the toggle, which is exactly the distinction docs/pod/04-display-rendering.md §4.5 draws between the two palettes.
    //
    // WRAP rather than DOT: the line breaks are chosen by text_wrap and arrive as an explicit '\n',
    // each line already measured to fit, so LVGL only has to honour them and size the height.
    s_name_label = lv_label_create(screen);
    lv_obj_set_style_text_font(s_name_label, &auris_text_24, LV_PART_MAIN);
    lv_obj_set_style_text_color(s_name_label, COLOR_ON_SURFACE, LV_PART_MAIN);
    lv_obj_set_style_text_align(s_name_label, LV_TEXT_ALIGN_CENTER, LV_PART_MAIN);
    lv_obj_set_width(s_name_label, NAME_W);
    lv_label_set_long_mode(s_name_label, LV_LABEL_LONG_WRAP);
    lv_obj_clear_flag(s_name_label, LV_OBJ_FLAG_CLICKABLE);
    layout_name_label(s_name); // empty: the default, until Service names the Pod

    // Confirmation, not information: it is visible exactly when the controls are, because every
    // degradation replaces the whole screen. So it has no amber or red variant and never will —
    // auris_icons_32 is one glyph in one colour (docs/pod/04-display-rendering.md §4.5).
    //
    // At the very bottom rather than under the toggle, now that the alias has taken the readable
    // part of the gap. Its 32 px is already deliberately subordinate (docs/pod/04-display-rendering.md §4.5) and the rim is where
    // something glanced at rather than read belongs.
    s_link_ok = lv_label_create(screen);
    lv_label_set_text(s_link_ok, AURIS_ICON_LINK_OK);
    lv_obj_set_style_text_font(s_link_ok, &auris_icons_32, LV_PART_MAIN);
    lv_obj_set_style_text_color(s_link_ok, STATUS_OK, LV_PART_MAIN);
    lv_obj_clear_flag(s_link_ok, LV_OBJ_FLAG_CLICKABLE); // placed by layout_lock_icon

    // Says the touch lock is on (docs/pod/05-touch-interaction.md §5.5); placed by layout_lock_icon.
    // The link indicator's colour, since it is shown only beside it.
    s_lock_icon = lv_label_create(screen);
    lv_label_set_text(s_lock_icon, AURIS_ICON_LOCK);
    lv_obj_set_style_text_font(s_lock_icon, &auris_icons_32, LV_PART_MAIN);
    lv_obj_set_style_text_color(s_lock_icon, STATUS_OK, LV_PART_MAIN);
    lv_obj_clear_flag(s_lock_icon, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_add_flag(s_lock_icon, LV_OBJ_FLAG_HIDDEN);

    // Full-screen, so a resync tap lands anywhere (docs/pod/02-usb-transport.md §2.8). It is hidden whenever the controls are
    // up, which is what keeps it from swallowing their touches.
    s_status = lv_obj_create(screen);
    lv_obj_set_size(s_status, CO5300_WIDTH, CO5300_HEIGHT);
    lv_obj_center(s_status);
    lv_obj_set_style_bg_opa(s_status, LV_OPA_TRANSP, LV_PART_MAIN);
    lv_obj_set_style_border_width(s_status, 0, LV_PART_MAIN);
    // No theme padding: the label is placed from the container's top edge (ui/status_layout.h),
    // and LVGL measures that from inside the padding.
    lv_obj_set_style_pad_all(s_status, 0, LV_PART_MAIN);
    lv_obj_clear_flag(s_status, LV_OBJ_FLAG_SCROLLABLE);
    lv_obj_add_flag(s_status, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_add_event_cb(s_status, status_event_cb, LV_EVENT_ALL, NULL);

    s_status_icon = lv_label_create(s_status);
    lv_obj_set_style_text_font(s_status_icon, &auris_icons_128, LV_PART_MAIN);
    lv_obj_align(s_status_icon, LV_ALIGN_CENTER, 0, AURIS_STATUS_ICON_Y);
    lv_obj_clear_flag(s_status_icon, LV_OBJ_FLAG_CLICKABLE);

    s_spinner = lv_spinner_create(s_status, 1000, 60);
    lv_obj_set_size(s_spinner, SPINNER_D, SPINNER_D);
    lv_obj_set_style_arc_width(s_spinner, SPINNER_W, LV_PART_MAIN);
    lv_obj_set_style_arc_width(s_spinner, SPINNER_W, LV_PART_INDICATOR);
    lv_obj_align(s_spinner, LV_ALIGN_CENTER, 0, AURIS_STATUS_ICON_Y);
    lv_obj_set_style_arc_color(s_spinner, COLOR_ARC_TRACK, LV_PART_MAIN);
    lv_obj_set_style_arc_color(s_spinner, STATUS_NEUTRAL, LV_PART_INDICATOR);
    lv_obj_clear_flag(s_spinner, LV_OBJ_FLAG_CLICKABLE);

    // Below centre, where the chord is still ~450 px wide — docs/pod/04-display-rendering.md §4.5's warning is about labels pushed
    // near the rim, where usable width collapses to 130-150 px.
    s_status_text = lv_label_create(s_status);
    lv_obj_set_style_text_font(s_status_text, &auris_text_24, LV_PART_MAIN);
    lv_obj_set_style_text_align(s_status_text, LV_TEXT_ALIGN_CENTER, LV_PART_MAIN); // two-line captions
    // By its top edge (ui/status_layout.h). The container is panel-sized, centred and unpadded, so
    // its top is the panel's.
    lv_obj_align(s_status_text, LV_ALIGN_TOP_MID, 0, CO5300_HEIGHT / 2 + AURIS_STATUS_TEXT_TOP);
    lv_obj_clear_flag(s_status_text, LV_OBJ_FLAG_CLICKABLE);

    apply_mute_appearance();

    // Boot state is "no Service has spoken yet", which is a fault view, not the controls. Starting
    // on the controls would show a working-looking slider to a Pod on a phone charger.
    show_view(VIEW_NO_SERVICE);
    s_view = VIEW_NO_SERVICE;
}

void main_screen_set_covered(bool covered)
{
    static bool s_covered;
    if (covered == s_covered)
    {
        return;
    }
    s_covered = covered;

    // Opacity, not LV_OBJ_FLAG_HIDDEN: the hidden flags belong to show_view(), which decides which
    // widgets a view has, and a second writer would fight it. At LV_OPA_TRANSP every draw call for
    // these widgets returns before rasterising anything, which is the whole point — the arc alone
    // was costing most of each slide frame. The objects stay live, so a press already on the mute
    // area (the pull that is opening the panel) keeps receiving its events.
    const lv_opa_t opa = covered ? LV_OPA_TRANSP : LV_OPA_COVER;
    lv_obj_t *scr = lv_scr_act();
    for (uint32_t i = 0; i < lv_obj_get_child_cnt(scr); i++)
    {
        lv_obj_set_style_opa(lv_obj_get_child(scr, (int32_t)i), opa, LV_PART_MAIN);
    }
}

void main_screen_apply_tunables(void)
{
    lv_arc_set_change_rate(s_arc, input_tunables()->arc_change_rate);
}

void main_screen_refresh_texts(void)
{
    // Only the fault views carry words; the controls show a name that is not ours to translate.
    if (s_view != VIEW_CONTROLS)
    {
        show_view(s_view);
    }
}

#ifdef POD_DEV_TOOLS
// A fixed name for the endpoint and the Pod while held, so every run lays out the same text.
#define BENCH_ALIAS "Desk microphone"

void main_screen_bench_hold(bool hold)
{
    s_bench_hold = hold;
    if (hold)
    {
        // Controllable, so the arc and the mute toggle answer the script as they answer a finger;
        // emit() drops what they produce.
        s_controllable = true;
        s_view = VIEW_CONTROLS;
        show_view(VIEW_CONTROLS);
        s_flow = AURIS_AUDIO_NAME_FLOW_CAPTURE;
        s_name[0] = '\0';
        layout_name_label(s_name);
        strncpy(s_alias, BENCH_ALIAS, sizeof(s_alias) - 1);
        s_alias[sizeof(s_alias) - 1] = '\0';
        update_panel_status();
        main_screen_bench_reset();
        return;
    }
    // Values the mailbox never carries as "already shown", so the next tick redecides the view,
    // re-adopts volume and mute from the current confirmation, and re-lays the real names: 0 is not
    // a sequence Core 0 publishes, 0xFF not a flow, and \x01 not a name.
    s_view_valid = false;
    s_adopted_seq = 0;
    s_flow = 0xFFu;
    s_name[0] = '\x01';
    s_name[1] = '\0';
    s_alias[0] = '\x01';
    s_alias[1] = '\0';
}

void main_screen_bench_reset(void)
{
    s_press_moved = false;
    s_pulling = false;
    s_arc_bracket = false;
    mute_hold_cancel();
    arc_hold_end();
    s_volume_pct = 50;
    lv_arc_set_value(s_arc, 50);
    s_muted = false;
    apply_mute_appearance();
}

void main_screen_bench_arc_point(uint8_t pct, lv_point_t *out)
{
    // The middle of the painted track, at the angle lv_arc gives `pct` (ARC_ROTATION, ARC_RANGE_DEG).
    lv_area_t c;
    lv_obj_get_coords(s_arc, &c);
    const int32_t r = ARC_OUTER_D / 2 - ARC_WIDTH / 2;
    const int16_t angle = (int16_t)(ARC_ROTATION + ARC_BG_START + (int32_t)pct * ARC_RANGE_DEG / ARC_MAX);
    out->x = (lv_coord_t)((c.x1 + c.x2) / 2 + (r * lv_trigo_cos(angle)) / LV_TRIGO_SIN_MAX);
    out->y = (lv_coord_t)((c.y1 + c.y2) / 2 + (r * lv_trigo_sin(angle)) / LV_TRIGO_SIN_MAX);
}
#endif

void main_screen_apply_state(const pod_render_state_event_t *snapshot)
{
#ifdef POD_DEV_TOOLS
    if (s_bench_hold)
    {
        return;
    }
#endif
    s_controllable = snapshot->controllable != 0u;

    // Before the view is decided, and before the early return below: Service sends the identity
    // ahead of the StateSync that reveals the controls precisely so they are already correct when
    // they appear. Updating a hidden label costs nothing — LVGL's invalidation walks the parents
    // and drops an area no hidden object can draw into.
    apply_audio_identity(snapshot);

    const view_t view = decide_view(snapshot);
    const bool alias_changed = strncmp(s_alias, snapshot->audio_alias, sizeof(s_alias)) != 0;
    if (alias_changed)
    {
        strncpy(s_alias, snapshot->audio_alias, sizeof(s_alias) - 1);
        s_alias[sizeof(s_alias) - 1] = '\0';
    }
    if (view != s_view || !s_view_valid)
    {
        if (view == VIEW_TRANSFER)
        {
            // The transfer takes the screen at once: a finger on the controls or the panel loses its
            // press without a release (Core 0 has closed the gesture's bracket already), and the
            // panel goes, committing what was changed in it.
            lv_port_cancel_press();
            // The mute button's press, if it was the one, returns as an abandoned press would; the
            // other gestures' state is reset by their next press. A touch lock in progress lets go
            // too, so neither its ring nor the thickened arc is left behind for the next view.
            mute_hold_cancel();
            arc_hold_end();
            press_anim_finish(false);
            settings_panel_dismiss();
        }
        s_view = view;
        s_view_valid = true;
        show_view(view);
        update_panel_status();
    }
    else if (alias_changed)
    {
        update_panel_status();
    }

    if (view != VIEW_CONTROLS)
    {
        // Nothing to mirror onto hidden widgets, and updating them would invalidate areas that
        // are not on screen.
        return;
    }

    // Adopt on a NEW confirmation, never on every tick. This is ipc/events.h's stated contract for
    // confirm_seq, and docs/pod/02-usb-transport.md §2.8's rule that between ChangeEnd and the answer the control stays exactly
    // where the user left it.
    //
    // Adopting the snapshot each tick instead produced precisely the flick docs/pod/02-usb-transport.md §2.8 predicted: the
    // first tick after release wrote the still-old confirmed value over the user's provisional
    // one, and the resync a moment later jumped it forward again. The snapshot always carries
    // volume and mute, so "there is something to read" is not the same as "there is something new
    // to believe" — only the sequence number distinguishes them.
    //
    // Core 0 already drops volume/mute from a StateSync that lands mid-bracket and applies only
    // its flags, without bumping the sequence (docs/pod/02-usb-transport.md §2.7, pod_state_apply_sync_flags_only), so a
    // confirmation cannot arrive to fight a gesture in progress.
    //
    // What it does keep is the field the gesture is NOT editing, with that field's own sequence
    // (docs/pod/02-usb-transport.md §2.7): a mute made elsewhere during a volume drag, a volume change during a mute
    // tap. Taken at once, mid-gesture, unless a finger is on that very control — then held, like a
    // confirmation, and taken after release.
    if (snapshot->muted_seq != s_adopted_muted_seq && !lv_obj_has_state(s_touch, LV_STATE_PRESSED))
    {
        s_adopted_muted_seq = snapshot->muted_seq;
        const bool muted = snapshot->muted != 0u;
        if (muted != s_muted)
        {
            s_muted = muted;
            apply_mute_appearance();
        }
    }
    if (snapshot->volume_seq != s_adopted_volume_seq && !lv_obj_has_state(s_arc, LV_STATE_PRESSED))
    {
        s_adopted_volume_seq = snapshot->volume_seq;
        s_volume_pct = (uint16_t)(snapshot->volume / BP_PER_PERCENT);
        lv_arc_set_value(s_arc, s_volume_pct);
    }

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
