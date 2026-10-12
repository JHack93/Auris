// Input and interaction calibration — the numbers that decide how the Pod feels rather than what
// it does.
//
// A third group beside tunables.h's link timing and pod_settings.h's user preferences
// (docs/pod/09-runtime-tunables.md §9): properties of this panel and this hardware. Nobody picks
// them; they are measured once and then left alone. They stay calibration, never user settings
// (user, 2026-10-12): a Dev-Release PC may push an override for the session, and nothing persists
// it. Their defaults and ranges are the contract's (tools/protocol-gen/schema/control_protocol.yaml,
// `tunables:`, group `input`), where the reasoning behind each number lives.
//
// Owned by Core 1, which reads them as it runs. A pushed set is clamped and adopted on Core 0
// (tunable_set.c) and reaches here through a latest-wins mailbox: Core 1 takes it between ticks, so
// no value changes in the middle of a gesture's handling — and while a transfer runs the controls are
// hidden anyway (docs/root/05-interoperability.md §5.3).
#pragma once

#include <stdbool.h>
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

    // How far a finger may travel before a press on the mute area stops being a tap.
    uint16_t move_cancel_px;

    // How far past either end of the arc's sweep a press still counts as aiming at that end.
    // Beyond it the press is in the dead gap and is refused, rather than snapping the volume to
    // 0 or to maximum because a thumb landed at the bottom of the panel.
    uint16_t arc_gap_tolerance_deg;

    // The arc's slew rate, in degrees per second.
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

// Core 1's live values.
const input_tunables_t *input_tunables(void);

// Core 0: hands Core 1 a whole new set, already clamped. Latest wins.
void input_tunables_publish(const input_tunables_t *values);

// Core 1, once per tick: adopts a set published since the last call. True when one was adopted, so
// the caller can push the values LVGL holds itself (the arc's change rate, the input read period).
bool input_tunables_take_update(void);
