// The operational screen: volume arc, mute toggle, and the touch handling that tells the two
// apart. Core 1 only (§3.2).
//
// What it owns is INPUT INTERPRETATION, not truth. Every gesture becomes an intent pushed to the
// Core 1 -> Core 0 ring; nothing here writes the mirror, and the arc's position between a gesture
// and its confirmation is the provisional value §2.8 defines, never a claim about the real device.
#pragma once

#include "ipc/events.h"

void main_screen_show(void);

// Called every Core 1 tick with the latest snapshot from the state mailbox. Cheap when nothing
// changed — it compares before touching a widget, so a steady screen invalidates nothing (§4.2).
void main_screen_apply_state(const pod_render_state_event_t *snapshot);
