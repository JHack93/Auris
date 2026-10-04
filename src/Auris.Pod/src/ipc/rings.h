// The two concrete cross-core rings (docs/pod/03-multicore.md §3.3): shared globals so Core 0's code
// (control_link.c, main.c) and Core 1's code (core1/interaction_sim.c) can each reach the one
// they produce into / consume from. Capacity matches the 16-entry figure already discussed in
// docs/pod/03-multicore.md §3.3/§3.5 (untested under heavy load there; unchanged here).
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
