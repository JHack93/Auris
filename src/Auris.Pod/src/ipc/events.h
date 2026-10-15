// Cross-core event shapes carried over the SPSC rings (ipc/event_ring.h), per docs/pod/03-multicore.md §3.3.
// Fixed-size, POD, no pointers — safe to copy byte-for-byte between cores.
#pragma once

#include <stdint.h>

#include "auris_protocol.h" // AURIS_AUDIO_ALIAS_LENGTH, AURIS_AUDIO_NAME_FLOW_*

// Core 0 -> Core 1: the Service-confirmed state mirror, carried by the latest-wins mailbox in
// ipc/state_mailbox.h rather than a ring — only the newest snapshot has any value, and a queue
// of them has an overflow policy that cannot be got right (see that header).
//
// The (future real) renderer never reads Core 0's state directly. In this build, Core 1's
// interaction simulator reads it instead of a real widget tree, so its simulated deltas move
// from Service's actual last-known state rather than a locally-guessed one.
// How much the Pod currently trusts its own mirror (docs/pod/02-usb-transport.md §2.8). Deliberately separate
// from pod_link_state_t: the link can be perfectly healthy while this is UNANSWERED, and merging
// the two would make "Service is gone" and "Service is alive but not answering" indistinguishable
// — the exact ambiguity this whole campaign exists to remove.
typedef enum
{
    POD_SYNC_CONFIRMED = 0,   // the mirror is what Service last said
    POD_SYNC_PENDING = 1,     // a gesture has closed and its confirmation has not arrived yet
    POD_SYNC_UNANSWERED = 2,  // a ResyncRequest went unanswered; the Pod no longer knows the values
} pod_sync_state_t;

typedef struct
{
    uint16_t volume;       // basis points, 0..10000 — CONFIRMED value, never the provisional one
    uint8_t muted;         // 0 or 1
    uint8_t link_state;    // pod_link_state_t
    uint8_t flags;         // StateSyncFlags as received (AURIS_STATE_SYNC_FLAGS_*)
    // 0 until the first StateSync of the session. Carried across rather than left on Core 0
    // because `flags == 0` means two different things and a consumer cannot tell them apart:
    // "Service has not said where we stand yet" and "Service said: not paired, no audio". Those
    // are two of the five states that look identical from the host, so collapsing them is exactly
    // the ambiguity the dev-tools page exists to remove (docs/service/06-entity-lifecycle.md §6.5).
    uint8_t flags_known;
    // 1 when Service has confirmed this Pod is paired with a present audio endpoint, so user
    // intent has a live counterpart to act on. Computed on Core 0 — the policy lives with the
    // state that decides it, not re-derived by every consumer.
    uint8_t controllable;
    // 1 while the host has suspended the bus: the PC is asleep, or the device is disabled in Device
    // Manager. Not a link state, because the session survives it — after a sleep Service carries on
    // with the same handle and says nothing (docs/pod/02-usb-transport.md §2.7). Implies controllable == 0.
    uint8_t bus_suspended;
    // 1 while a Bulk transfer holds off normal operation (pod_state.h). Implies controllable == 0.
    uint8_t transfer_busy;
    // Only meaningful while link_state is REJECTED: 1 when Service expects an older protocol than
    // this firmware's, so the PC software is the side to update (docs/service/16-pod-protocol.md §16.2).
    uint8_t pc_outdated;
    uint8_t sync_state;    // pod_sync_state_t
    // Bumped on every applied StateSync, so the consumer can tell a *new confirmation* from a
    // re-publish caused by something else (a link change, a flags-only update). This is what lets
    // Core 1 hold the user's value: it adopts volume/muted only when this number moves, and
    // otherwise leaves the displayed value exactly where the gesture left it (docs/pod/02-usb-transport.md §2.8).
    uint32_t confirm_seq;
    // Bumped when a StateSync that landed mid-bracket delivered the one field the gesture is NOT
    // editing (docs/pod/02-usb-transport.md §2.7): volume during a mute bracket, mute during a volume
    // bracket. Not a confirmation — confirm_seq does not move and sync_state is untouched — but a
    // fact about the other control, which Core 1 adopts at once unless a finger is on that control.
    uint32_t volume_seq;
    uint32_t muted_seq;
    // Which endpoint this Pod is driving, from AudioName (docs/service/16-pod-protocol.md §16.4).
    // Carried in the mirror rather than in a mailbox of its own, unlike the diagnostics below:
    // this is protocol truth that changes only when Service speaks, which is exactly what the
    // mirror is for. It is deliberately NOT guarded by confirm_seq — that number means "a new
    // confirmation of volume and mute", and an identity says nothing about either. A consumer
    // compares the fields themselves, which is cheap and has no provisional value to protect.
    uint8_t audio_flow; // AURIS_AUDIO_NAME_FLOW_*; meaningless while audio_identity_known is 0
    // 0 until the first AudioName of the session, for the same reason flags_known exists: a
    // default flow is a guess about the user's hardware, and "not told yet" must be tellable
    // apart from "told". Reset on every session boundary (pod_state_set_link) — the identity
    // belonged to the Service that is gone.
    uint8_t audio_identity_known;
    // The wire alias is UTF-8 and null-PADDED, not null-terminated: a name that fills all 24
    // bytes carries no terminator at all. Hence the extra byte, forced on arrival, so every
    // consumer can treat this as an ordinary C string.
    char audio_alias[AURIS_AUDIO_ALIAS_LENGTH + 1];
    // This Pod's own saved name, from PodName (docs/service/16-pod-protocol.md §16.7). Same rules as
    // the alias: not guarded by confirm_seq, reset on every session boundary, NUL forced on
    // arrival. Empty means either "not told yet" or "told: no name" — the consumer shows its own
    // default in both cases, so unlike the identity above no `_known` flag is needed to tell them
    // apart.
    char pod_name[AURIS_POD_NAME_LENGTH + 1];
} pod_render_state_event_t;

#ifdef POD_DEV_TOOLS
// Core 0 -> Core 1: everything the dev-tools page needs that Core 0 owns and the state mirror above
// deliberately does not (docs/pod/03-multicore.md §3.5, and docs/pod/04-display-rendering.md §4.9).
// Dev builds only: a normal release carries none of it.
//
// Kept separate from pod_render_state_event_t rather than bolted onto it, for the same reason the
// two are separate mailboxes: the mirror is protocol truth and changes only when Service speaks,
// while these are counters that move constantly. Merging them would republish the mirror on every
// counter tick and blur "the state changed" into "a number moved".
//
// This is telemetry, so it is read best-effort: the ring occupancies are sampled from the core
// that owns only one end of each ring. A number that is one stale is not a problem here; a number
// that cannot be seen at all is, which is the whole point of the page.
typedef struct
{
    uint32_t rx_count;     // catalog frames accepted since boot
    uint32_t last_rx_ms;   // to_ms_since_boot of the last accepted frame; meaningless while last_rx_id is 0
    uint32_t tx_dropped;         // auris_link_tx_dropped() — since boot
    uint32_t tx_dropped_session; // auris_link_tx_dropped_session() — since this session's Handshake
    uint32_t tx_stall_ms;  // auris_link_tx_stall_ms() — 0 when nothing is in flight
    uint16_t intent_used;  // Core 1 -> Core 0 ring occupancy
    uint16_t inject_used;  // Core 0 -> Core 1 ring occupancy
    uint16_t ring_capacity;
    uint16_t intent_peak;  // high-water marks: the only reading that survives between page refreshes,
    uint16_t inject_peak;  // both taken by Core 0 (control_link.c) and zeroed by "Reset peaks"
    uint16_t ring_dropped; // pushes refused because a ring was full, both rings summed
    // GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8): intents control_link_poll
    // took from the ring and threw away, by reason, and the ChangeStarts it handed to the link.
    uint16_t changes_sent;
    uint16_t discarded_link;
    uint16_t discarded_suspended;
    uint16_t discarded_transfer;
    uint16_t discarded_unanswered;
    uint16_t discarded_swallowed;
    uint8_t last_rx_id;    // AURIS_MSG_* of the last accepted frame; 0 = none since boot
    uint8_t tx_pending;    // auris_link_tx_pending()
    uint8_t bracket_open;  // Core 0's own view — it is the one writing the brackets
    uint8_t resync_phase;  // control_link.c's resync_phase_t
} pod_diag_event_t;
#endif

typedef enum
{
    POD_INJECT_VOLUME = 0,
    POD_INJECT_MUTE = 1,
} pod_inject_kind_t;

// Core 0 -> Core 1: injected intent (SetVolume/SetMute, docs/service/16-pod-protocol.md §16.1) —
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

// What a bracket edits, carried as POD_INTENT_CHANGE_START's value. Core 1 knows it the moment the
// finger lands on a control; Core 0 needs it from that same moment, because a StateSync can land
// before the bracket's first delta, and Core 0 keeps the other field of a mid-bracket sync
// (docs/pod/02-usb-transport.md §2.7). Internal to the Pod: the wire's ChangeStart carries no kind.
typedef enum
{
    POD_BRACKET_UNKNOWN = 0, // treated as editing both: every value is dropped, as before kinds existed
    POD_BRACKET_VOLUME = 1,
    POD_BRACKET_MUTE = 2,
} pod_bracket_kind_t;

typedef enum
{
    POD_INTENT_CHANGE_START = 0,
    POD_INTENT_VOLUME_DELTA = 1,
    POD_INTENT_MUTE_DELTA = 2,
    POD_INTENT_CHANGE_END = 3,
    // A touch while the Pod is in UNANSWERED (docs/pod/02-usb-transport.md §2.8). It carries no value and opens no bracket:
    // the controls are hidden there because the Pod does not know what they would be editing
    // from, so a touch means only "ask Service again". Routed through this ring like any other
    // touch rather than synthesized on Core 0, for the same reason injection is (see above).
    POD_INTENT_RESYNC_REQUEST = 4,
    // Not a touch: Core 1 reporting that the updating screen is completely on the panel — rendered,
    // and the last band's transfer finished (docs/pod/10-firmware-update.md §10.2). Core 0 acks EnterLoader on it and
    // reboots into the loader. Carried on this ring because it is the one Core 1 -> Core 0 path.
    POD_INTENT_LOADER_READY = 5,
    // A tap on the no-service view (docs/pod/02-usb-transport.md §2.7). Core 0 decides whether it asks Service for a fresh
    // session: only in SERVICE_UNAVAILABLE and only with nothing left in flight.
    POD_INTENT_RECONNECT_REQUEST = 6,
} pod_intent_kind_t;

// Core 1 -> Core 0: user-intent (here, simulated-interaction) semantic events — the same shape
// a real ChangeStart/delta/ChangeEnd bracket from touch would produce (docs/pod/05-touch-interaction.md §5.2/§5.3).
typedef struct
{
    uint8_t kind;   // pod_intent_kind_t
    uint16_t value; // CHANGE_START: pod_bracket_kind_t. VOLUME_DELTA: new volume (bp). MUTE_DELTA: new muted (0/1). unused otherwise.
} pod_intent_event_t;
