// Core 0 -> Core 1 state mirror: a single-slot, latest-wins mailbox, NOT a queue.
//
// Why not the ring it used to share with injected intent (docs/pod/03-multicore.md §3.3/§3.5): an
// unconsumed older snapshot has no value, only the newest one does. Carried on a ring, a burst
// of StateSync messages longer than the ring is deep — Core 1 drains only on its tick, and not
// at all while a bracket is running — overflows, and dropping the *newest* means the final,
// correct snapshot is the one lost, leaving the mirror permanently wrong with nothing left to
// correct it. Dropping the oldest instead is the right policy for this data but cannot be
// implemented in that ring: `tail` is the consumer's alone, and event_ring_pop copies the slot
// before advancing it, so a producer reclaiming the oldest slot could overwrite a copy already
// in progress. A mailbox sidesteps the question entirely — there is no capacity to exceed, so
// no overflow policy to get wrong, and the newest value always wins by construction.
//
// Injected intent stays on the ring, where every event genuinely must be delivered.
#pragma once

#include "ipc/events.h"

// Core 0 only. Overwrites whatever was there.
void pod_state_mailbox_publish(const pod_render_state_event_t *value);

// Core 1 only. Always yields a consistent snapshot — never a mix of two publishes. Before the
// first publish it reads back zeroed, which is WAITING_HANDSHAKE and not controllable: the
// correct thing to assume when Core 0 has not spoken yet.
void pod_state_mailbox_read(pod_render_state_event_t *out);
