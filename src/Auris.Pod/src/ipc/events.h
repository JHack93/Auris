// Cross-core event shapes carried over the SPSC rings (ipc/event_ring.h), per Pod CLAUDE.md §3.3.
// Fixed-size, POD, no pointers — safe to copy byte-for-byte between cores.
#pragma once

#include <stdint.h>

// Core 0 -> Core 1: the Service-confirmed state mirror, pushed whenever it changes so the
// (future real) renderer never needs to read Core 0's state directly. In this build, Core 1's
// interaction simulator reads it instead of a real widget tree, so its simulated deltas move
// from Service's actual last-known state rather than a locally-guessed one.
typedef struct
{
    uint16_t volume;      // basis points, 0..10000
    uint8_t muted;         // 0 or 1
    uint8_t link_active;   // 1 once Handshake has been sent and not since rejected
} pod_render_state_event_t;

typedef enum
{
    POD_INTENT_CHANGE_START = 0,
    POD_INTENT_VOLUME_DELTA = 1,
    POD_INTENT_MUTE_DELTA = 2,
    POD_INTENT_CHANGE_END = 3,
} pod_intent_kind_t;

// Core 1 -> Core 0: user-intent (here, simulated-interaction) semantic events — the same shape
// a real ChangeStart/delta/ChangeEnd bracket from touch would produce (Pod CLAUDE.md §5.2/§5.3).
typedef struct
{
    uint8_t kind;   // pod_intent_kind_t
    uint16_t value; // VOLUME_DELTA: new volume (bp). MUTE_DELTA: new muted (0/1). unused otherwise.
} pod_intent_event_t;
