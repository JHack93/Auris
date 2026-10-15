// The two concrete cross-core rings (docs/pod/03-multicore.md §3.3): shared globals so Core 0's code
// (control_link.c, main.c) and Core 1's code (core1/interaction_sim.c) can each reach the one
// they produce into / consume from. 16 slots (15 usable) is measured to be far more than load needs;
// the overflow policy below is what keeps a full ring from breaking a bracket (docs/pod/03-multicore.md §3.5).
#pragma once

#include "ipc/event_ring.h"

#define POD_RING_CAPACITY 16

// The state mirror does NOT travel on a ring — see ipc/state_mailbox.h for why.
extern event_ring_t g_inject_ring; // Core 0 -> Core 1, doorbell 0, consumer = core 1
extern event_ring_t g_intent_ring; // Core 1 -> Core 0, doorbell 1, consumer = core 0

// Call once from Core 0, before multicore_launch_core1 — sets up both rings' shared storage.
// Each core still separately calls event_ring_arm_consumer() on the ring *it* consumes, since
// the doorbell IRQ must be installed from the core that will receive it (NVIC is per-core).
void pod_rings_init(void);

// Core 1 only (the intent ring's producer). Whether `pushes` intents that are not a ChangeEnd fit
// while still leaving one slot for the ChangeEnd of whatever bracket is open, so a full ring can
// drop a delta (which the post-ChangeEnd resync repairs) but never strand a bracket open on the
// host (docs/pod/03-multicore.md §3.5).
static inline bool pod_intent_ring_has_room(uint16_t pushes)
{
    return event_ring_free(&g_intent_ring) >= (uint16_t)(pushes + 1u);
}
