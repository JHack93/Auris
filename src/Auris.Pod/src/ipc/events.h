// Cross-core event shapes carried over the SPSC rings (ipc/event_ring.h), per Pod CLAUDE.md §3.3.
// Fixed-size, POD, no pointers — safe to copy byte-for-byte between cores.
#pragma once

#include <stdint.h>

// Core 0 -> Core 1: the Service-confirmed state mirror, carried by the latest-wins mailbox in
// ipc/state_mailbox.h rather than a ring — only the newest snapshot has any value, and a queue
// of them has an overflow policy that cannot be got right (see that header).
//
// The (future real) renderer never reads Core 0's state directly. In this build, Core 1's
// interaction simulator reads it instead of a real widget tree, so its simulated deltas move
// from Service's actual last-known state rather than a locally-guessed one.
typedef struct
{
    uint16_t volume;       // basis points, 0..10000
    uint8_t muted;         // 0 or 1
    uint8_t link_state;    // pod_link_state_t
    uint8_t flags;         // StateSyncFlags as received (AURIS_STATE_SYNC_FLAGS_*)
    // 1 when Service has confirmed this Pod is paired with a present audio endpoint, so user
    // intent has a live counterpart to act on. Computed on Core 0 — the policy lives with the
    // state that decides it, not re-derived by every consumer.
    uint8_t controllable;
} pod_render_state_event_t;

typedef enum
{
    POD_INJECT_VOLUME = 0,
    POD_INJECT_MUTE = 1,
} pod_inject_kind_t;

// Core 0 -> Core 1: injected intent (SetVolume/SetMute, src/Auris.Service/CLAUDE.md §16.1) —
// Core 0 asking Core 1 to act as though the user had just done this on the display. Routed
// through Core 1 rather than answered on Core 0 so it travels the *same* path real touch will:
// the intent ring, the bracket shape, and (once LVGL exists) the widget actually moving.
// Synthesizing the bracket on Core 0 would be shorter and would test nothing.
//
// Unlike the state mirror, every one of these must be delivered — a debug command that silently
// did nothing would be worse than useless — so this one keeps a ring.
typedef struct
{
    uint8_t kind;   // pod_inject_kind_t
    uint16_t value; // VOLUME: basis points. MUTE: 0/1.
} pod_inject_event_t;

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
