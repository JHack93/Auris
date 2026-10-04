// Core 0: the Control-channel protocol state machine (docs/pod/03-multicore.md §3.2). Dispatches
// Service->Pod frames as they arrive, drains Core 1's intents into real Pod->Service frames.
#pragma once

#include "pod_state.h"

// Registers this module as the Control channel's receiver. Call before tud_init(): inbound frames
// are delivered by the transport as transfers complete, not fetched by control_link_poll().
void control_link_init(pod_state_t *state);

// Call once per Core 0 loop wake, to forward whatever Core 1 has queued. Non-blocking: does
// nothing if there is no pending intent.
void control_link_poll(pod_state_t *state);
