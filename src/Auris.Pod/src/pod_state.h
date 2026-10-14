// Core-0-owned mirror of "what Service last told/confirmed" (docs/pod/03-multicore.md §3.2: "the single
// local mirror of Service's last-confirmed state — a read cache ... never an independent
// source of truth", root CLAUDE.md §4.2, docs/root/05-interoperability.md §5.1). Touched only from Core 0; Core 1 only ever sees
// snapshots of it pushed over ipc/rings.h's state ring.
#pragma once

#include <stdint.h>

#include "auris_protocol.h" // AURIS_AUDIO_ALIAS_LENGTH
#include "ipc/events.h"

typedef enum
{
    POD_LINK_WAITING_HANDSHAKE = 0,
    POD_LINK_ACTIVE = 1,
    POD_LINK_REJECTED = 2,
    // Service was forced down without sending ServiceStopping (a crash, a kill, a debugger
    // stop). USB gives no native signal for this — SOF and bus suspend are driven by the host
    // controller regardless of whether the one application talking to the device is alive — so
    // it is detected lazily, off traffic Pod was sending anyway
    // (docs/service/16-pod-protocol.md §16.5). Recovery is a fresh HandshakeRequest, nothing else.
    POD_LINK_SERVICE_UNAVAILABLE = 3,
    // Service sent EnterLoader (docs/pod/10-firmware-update.md §10.2): Core 1 is drawing the updating screen, and once
    // it is on the panel Core 0 acks and reboots into the boot ROM's loader. Terminal — nothing
    // leaves this state but that reboot, so every later frame and bus event is ignored.
    POD_LINK_UPDATING = 4,
} pod_link_state_t;

typedef struct
{
    uint16_t volume; // basis points, 0..10000 — the CONFIRMED value only (docs/pod/02-usb-transport.md §2.8)
    uint8_t muted;    // 0 or 1
    pod_link_state_t link_state;
    // How far the Pod trusts the two fields above (docs/pod/02-usb-transport.md §2.8). The provisional value the user is
    // looking at is NOT held here: it belongs to the side that owns the display, and putting it
    // in the mirror would be the very conflation docs/pod/02-usb-transport.md §2.8 exists to undo.
    pod_sync_state_t sync_state;
    uint32_t confirm_seq; // bumped on every applied StateSync; see ipc/events.h
    uint32_t volume_seq;  // bumped when a mid-bracket sync delivers only the volume; see ipc/events.h
    uint32_t muted_seq;   // the same for mute
    // Last StateSyncFlags received (AURIS_STATE_SYNC_FLAGS_*). `flags_known` stays 0 until the
    // first StateSync arrives: between Handshake and that first message the Pod has been told
    // nothing about whether it is even paired, which is NOT the same as being told it is
    // orphaned, and must not be defaulted into either (docs/service/06-entity-lifecycle.md §6.5).
    uint8_t flags;
    uint8_t flags_known;
    // What this Pod is driving, from AudioName (docs/service/16-pod-protocol.md §16.4) — the endpoint's
    // alias and its direction. `audio_identity_known` stays 0 until the first AudioName of the
    // session, exactly as flags_known does and for the same reason: a direction the Pod picked for
    // itself is a guess about the user's hardware, not something Service said.
    uint8_t audio_flow; // AURIS_AUDIO_NAME_FLOW_*
    uint8_t audio_identity_known;
    char audio_alias[AURIS_AUDIO_ALIAS_LENGTH + 1]; // NUL forced on arrival; see ipc/events.h
    // This Pod's own saved name, from PodName (docs/service/16-pod-protocol.md §16.7). Empty until told, and empty when told
    // there is none; see ipc/events.h.
    char pod_name[AURIS_POD_NAME_LENGTH + 1];
    // The host has suspended the bus (docs/pod/02-usb-transport.md §2.7). Kept apart from link_state on purpose: a session
    // outlives a suspend — after a PC sleep the bus resumes and Service carries on with the same
    // handle, sending nothing — so folding this into SERVICE_UNAVAILABLE, which only a
    // HandshakeRequest leaves, would strand the Pod there after every wake.
    uint8_t bus_suspended;
    // A Bulk transfer is in progress (bulk_transfer.c): from its header until its reply has been
    // delivered or it fails. Normal operation is held off meanwhile — no intent, the controls replaced
    // by a spinner — which is the channel exclusivity rule (docs/pod/02-usb-transport.md §2.3).
    uint8_t transfer_busy;
    // Which side a rejected handshake blames (pod_state_set_rejected); 0 in every other link state.
    uint8_t pc_outdated;
} pod_state_t;

// True when user intent has a live counterpart to act on: the link is up, Service has told us
// where we stand, and that answer was "paired, with the audio endpoint present". Anything else
// means volume/mute must not be presented as live-controllable
// (docs/service/06-entity-lifecycle.md §6.2's PairedAudioUnavailable row).
//
// Paired clear with AudioAvailable set is the one unused combination and is treated as orphaned
// regardless, defensively, per docs/service/06-entity-lifecycle.md §6.5 — which requiring both bits gives for free.
uint8_t pod_state_is_controllable(const pod_state_t *state);

void pod_state_init(pod_state_t *state);

// Each of these pushes a fresh snapshot to Core 1 over the state ring, so the interaction
// simulator's next simulated delta starts from real truth.
//
// There is deliberately no set_volume/set_muted pair. Volume and mute only ever change here
// because Service said so, which always arrives as a StateSync — a free single-field setter
// would be a way to write the mirror without Service confirming it, which is the exact thing
// docs/root/05-interoperability.md §5.1 forbids. The one-field appliers below take a field FROM
// a StateSync, for the mid-bracket case only.
void pod_state_set_link(pod_state_t *state, pod_link_state_t link_state);

// Applies every field of a StateSync in one publish, rather than three. `flags` is carried into
// the state (and so to Core 1) rather than discarded: it is the only thing that distinguishes
// "no update because nothing changed" from "no live counterpart exists at all"
// (docs/service/06-entity-lifecycle.md §6.5).
void pod_state_apply_sync(pod_state_t *state, uint16_t volume, uint8_t muted, uint8_t flags);

// Applies only the availability flags of a StateSync, discarding its volume and mute.
//
// Used while a change bracket is open. Volume and mute would fight the gesture in progress, and
// Service's post-ChangeEnd resync supersedes them anyway; the flags are a different kind of fact
// — they say whether the gesture has any live counterpart at all, so they must land immediately
// rather than wait for the bracket to close.
void pod_state_apply_sync_flags_only(pod_state_t *state, uint8_t flags);

// Mid-bracket, with the gesture's kind known (docs/pod/02-usb-transport.md §2.7): applies the flags
// and the ONE field the gesture is not editing, bumping that field's sequence — volume during a
// mute bracket, mute during a volume bracket. The gesture's own field is dropped as above. Neither
// bumps confirm_seq nor moves sync_state: the gesture is still unconfirmed, and the post-ChangeEnd
// resync is still what confirms it.
void pod_state_apply_sync_volume_only(pod_state_t *state, uint16_t volume, uint8_t flags);
void pod_state_apply_sync_muted_only(pod_state_t *state, uint8_t muted, uint8_t flags);

// Applies an AudioName: which endpoint this Pod is driving and in which direction
// (docs/service/16-pod-protocol.md §16.4). `alias` is the 24 raw wire bytes — UTF-8, null-padded,
// possibly unterminated — and is copied, never retained.
//
// Its own entry point rather than a field of a StateSync, because Service sends the two on
// different triggers and in a deliberate order: identity first, so the Pod already knows what it
// is driving at the moment the controls appear. It does NOT bump confirm_seq — an identity
// confirms nothing about volume or mute, and bumping it would make a rename look like a
// confirmation and overwrite a value the user is still holding provisionally (docs/pod/02-usb-transport.md §2.8).
void pod_state_apply_audio_name(pod_state_t *state, uint8_t flow, const uint8_t *alias);

// Applies a PodName (docs/service/16-pod-protocol.md §16.7). `name` is the 24 raw wire bytes, same
// encoding and same handling as AudioName's alias; it does not bump confirm_seq either.
void pod_state_apply_pod_name(pod_state_t *state, const uint8_t *name);

// Moves only the trust level (docs/pod/02-usb-transport.md §2.8), leaving volume/mute untouched and NOT bumping confirm_seq —
// so a consumer holding the user's provisional value keeps holding it. PENDING is set when a
// bracket closes; UNANSWERED when the direct question that followed went unanswered.
void pod_state_set_sync_state(pod_state_t *state, pod_sync_state_t sync_state);

// Moves only the bus-suspended flag. Deliberately not a session boundary: flags, identity, name
// and values all stay, because the session they belong to is still the current one.
void pod_state_set_bus_suspended(pod_state_t *state, uint8_t suspended);

// Moves only the transfer flag. Not a session boundary either: the session, its pairing and its
// values all carry on through a transfer.
void pod_state_set_transfer_busy(pod_state_t *state, uint8_t busy);

// A HandshakeRejected: the REJECTED session boundary, carrying the version Service expects. Older
// than this firmware's means the PC software is out of date, otherwise the firmware is
// (docs/service/16-pod-protocol.md §16.2).
void pod_state_set_rejected(pod_state_t *state, uint16_t expected_protocol_version);

// Re-publishes the current state to Core 1 without changing it (used right after the initial
// Handshake reply, so Core 1 has a first snapshot to work from).
void pod_state_publish(const pod_state_t *state);
