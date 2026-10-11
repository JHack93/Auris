// Input and interaction calibration — the numbers that decide how the Pod feels rather than what
// it does.
//
// A THIRD group, deliberately not folded into either of the two in tunables.h (docs/pod/09-runtime-tunables.md §9):
//
//   SERVICE-OWNED (tunables.h)      one half of a relationship whose other half lives on the PC.
//   POD-OWNED, PERSISTED (pod_settings.h)  preferences a user picks, which must survive a reboot
//                                   with no PC present at all.
//   POD-OWNED, CALIBRATION (here)   properties of this panel and this hardware. Nobody picks
//                                   them; they are measured once and then left alone.
//
// They are not persisted, and that is a decision rather than an omission. pod_settings' record
// shape IS the on-flash layout — its size selects the slot size and therefore where every record
// in the journal lives (docs/pod/09-runtime-tunables.md §9.5) — so growing it costs a POD_SETTINGS_LAYOUT_VERSION bump and a
// migration, which is a lot to spend on values that change when a developer measures something,
// not when a user prefers something. If they ever do become user-facing, moving them into that
// record is the right answer and this file's accessors are already the shape it needs.
//
// Runtime state behind accessors rather than #defines, for tunables.h's stated reason: making one
// settable later should be a message and a setter call, not a hunt for a constant baked into a
// comparison. Setters clamp rather than reject, so a bad value degrades to something workable
// instead of leaving the panel unusable — the same rule tunables.c follows.
#pragma once

#include <stdint.h>

typedef struct
{
    // Core 1's loop period. The ceiling on how often LVGL takes touch samples between frames,
    // because LVGL cannot read its input device more often than lv_timer_handler runs — keep it
    // well under read_period_ms or the read period stops being in charge of the rate.
    uint16_t tick_ms;

    // How often LVGL takes what the touch driver has queued. Since 2026-10-11 this no longer sets
    // how often the controller is read — its own interrupts do that, every report it raises — only
    // how soon on an idle screen a reading reaches LVGL: up to one period late, plus the loop's.
    uint16_t read_period_ms;

    // How far a finger may travel before a press on the mute area stops being a tap. A finger is
    // a soft contact patch whose reported centroid drifts, so this cannot be tight: 24 px (~1.8 mm
    // at 326 ppi) cancelled taps nobody meant as a drag.
    uint16_t move_cancel_px;

    // How far past either end of the arc's sweep a press still counts as aiming at that end.
    // Beyond it the press is in the dead gap and is refused, rather than snapping the volume to
    // 0 or to maximum because a thumb landed at the bottom of the panel.
    uint16_t arc_gap_tolerance_deg;

    // The arc's slew rate, in degrees per second. LVGL's own default of 720 smooths a fast drag
    // into visible lag across a 270 degree sweep.
    uint16_t arc_change_rate;

    // How long a contact may go without a fresh interrupt before the controller is asked directly.
    // A stuck-state guard, not polling: it can only run while a finger is already down.
    uint16_t contact_confirm_ms;

    // The settings panel and its pages follow the finger, and on release either finish the
    // movement or go back (ui/settings_panel.c). These three decide which, and how fast:
    //
    // How far along its travel a panel must have been dragged, in percent, for a release with no
    // flick to finish the movement rather than undo it.
    uint16_t slide_commit_pct;
    // A release faster than this (px/s) in the direction of travel finishes the movement however
    // little of it was dragged; faster than this the other way undoes it however much was.
    uint16_t slide_fling_px_s;
    // How fast a released panel travels the rest of the way.
    uint16_t slide_settle_px_s;

    // Momentum scrolling (the panel's list, tall pages): a list released moving faster than this
    // (px/s) carries on, slowing at scroll_decel_px_s2 until it stops or reaches an end.
    uint16_t scroll_fling_min_px_s;
    uint16_t scroll_decel_px_s2;
} input_tunables_t;

const input_tunables_t *input_tunables(void);

uint16_t input_tunables_set_tick_ms(uint16_t value);
uint16_t input_tunables_set_read_period_ms(uint16_t value);
uint16_t input_tunables_set_move_cancel_px(uint16_t value);
uint16_t input_tunables_set_arc_gap_tolerance_deg(uint16_t value);
uint16_t input_tunables_set_arc_change_rate(uint16_t value);
uint16_t input_tunables_set_contact_confirm_ms(uint16_t value);
uint16_t input_tunables_set_slide_commit_pct(uint16_t value);
uint16_t input_tunables_set_slide_fling_px_s(uint16_t value);
uint16_t input_tunables_set_slide_settle_px_s(uint16_t value);
uint16_t input_tunables_set_scroll_fling_min_px_s(uint16_t value);
uint16_t input_tunables_set_scroll_decel_px_s2(uint16_t value);
