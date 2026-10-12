// Core 0: the Control-channel protocol state machine (docs/pod/03-multicore.md §3.2). Dispatches
// Service->Pod frames as they arrive, drains Core 1's intents into real Pod->Service frames.
#pragma once

#include <stdbool.h>

#include "pod_state.h"

// Registers this module as the Control channel's receiver, and bulk_transfer.c as the Data
// channel's. Call before tud_init(): inbound frames are delivered by the transport as transfers
// complete, not fetched by control_link_poll().
void control_link_init(pod_state_t *state);

// Call once per Core 0 loop wake, to forward whatever Core 1 has queued. Non-blocking: does
// nothing if there is no pending intent.
void control_link_poll(pod_state_t *state);

// From bulk_transfer.c. A transfer has begun: any gesture is dropped — closed on the Pod's side
// only, since Service treats its bracket as closed when it sends the header — and so is any resync
// wait, which the transfer's own StateSync supersedes.
void control_link_on_transfer_begin(void);

// A transfer has ended. `replied`: its reply reached the host, so Service owes a StateSync now and
// the Pod waits the short grace for it; otherwise the Pod asks for one straight away. Either way an
// unanswered question ends in UNANSWERED, as after a gesture (docs/pod/02-usb-transport.md §2.8).
void control_link_on_transfer_end(bool replied);
