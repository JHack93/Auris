// The operational screen: volume arc, mute toggle, and the touch handling that tells the two
// apart. Core 1 only (docs/pod/03-multicore.md §3.2).
//
// What it owns is INPUT INTERPRETATION, not truth. Every gesture becomes an intent pushed to the
// Core 1 -> Core 0 ring; nothing here writes the mirror, and the arc's position between a gesture
// and its confirmation is the provisional value docs/pod/02-usb-transport.md §2.8 defines, never a claim about the real device.
#pragma once

#include <stdbool.h>

#include "ipc/events.h"

void main_screen_show(void);

// Called every Core 1 tick with the latest snapshot from the state mailbox. Cheap when nothing
// changed — it compares before touching a widget, so a steady screen invalidates nothing (docs/pod/04-display-rendering.md §4.2).
void main_screen_apply_state(const pod_render_state_event_t *snapshot);

// Redraws whatever words the screen shows, after the language changed (ui/i18n.h).
void main_screen_refresh_texts(void);

// Pushes the input tunables a widget holds itself (the arc's change rate) after a new set was
// adopted (ui/input_tunables.h).
void main_screen_apply_tunables(void);

// While the settings panel is anywhere on screen, the main screen is not drawn at all (see the
// slide note in ui/settings_panel.c). Cheap to call repeatedly; only a change does anything.
void main_screen_set_covered(bool covered);

// Shows or hides the touch lock's icon beside the link indicator after the setting changed
// (docs/pod/05-touch-interaction.md §5.5). The hold times themselves are read at each press.
void main_screen_refresh_touch_lock(void);

#ifdef POD_DEV_TOOLS
#include "lvgl.h"

// The render benchmark (ui/render_bench.h) needs the same screen on every run, whatever the link
// is doing. While held, the controls are shown and controllable, with a fixed name and endpoint
// alias, and the mailbox is ignored; the script's gestures run the real handlers, and what they
// would emit is dropped, so nothing reaches Service. On release the next snapshot is adopted as if
// it were the first, so the screen returns to the real state.
void main_screen_bench_hold(bool hold);

// Back to the held starting pose: volume 50, unmuted, no gesture or animation in progress.
void main_screen_bench_reset(void);

// Where a finger touches the arc to mean `pct` (0..100), on the screen.
void main_screen_bench_arc_point(uint8_t pct, lv_point_t *out);

// GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8): what became of every press on
// the controls, for the lost-gesture hunt. Core 1 only; read by the Gestures page, zeroed by its
// Reset. Removed with the page once the cause is found.
typedef struct
{
    uint32_t arc_presses;      // every press that landed on the arc
    uint32_t arc_begun;        // ... that opened a bracket
    uint32_t arc_uncontrollable; // refused: not controllable
    uint32_t arc_ring_full;    // refused: no room in the intent ring
    uint32_t arc_dead_gap;     // refused: in the arc's dead gap
    uint32_t arc_hold_dropped; // touch lock: moved before the hold time, so the press did nothing
    uint32_t arc_press_lost;   // a bracket closed by PRESS_LOST rather than a release
    uint32_t deltas_refused;   // values dropped mid-gesture for want of ring room
    uint32_t mute_presses;     // every press that landed on the mute disc
    uint32_t mute_begun;       // ... that sent a toggle
    uint32_t mute_moved;       // ... that moved past the tap limit (a pull, or nothing)
    uint32_t mute_pulls;       // ... of which became the settings pull
    uint32_t mute_hold_short;  // touch lock: released before the hold time, so nothing was sent
    uint32_t mute_press_lost;  // ... that LVGL ended with PRESS_LOST
    uint32_t mute_uncontrollable; // refused: not controllable
    uint32_t mute_ring_full;   // refused: no room in the intent ring
} gesture_probe_t;

const gesture_probe_t *main_screen_gesture_probe(void);
void main_screen_gesture_probe_reset(void);
#endif
