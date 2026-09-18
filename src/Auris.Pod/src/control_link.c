#include "control_link.h"

#include <string.h>

#include "auris_link.h"
#include "auris_protocol.h"
#include "ipc/events.h"
#include "ipc/rings.h"
#include "pod_version.h"

// ---------------------------------------------------------------------------------------------
// Framing
//
// One Interrupt transfer carries one or more WHOLE frames; a frame never spans two transfers.
// USB preserves transfer boundaries end to end, and every frame in the catalog is at most 26
// bytes against a 64-byte max packet (src/Auris.Service/CLAUDE.md §16.1), so a frame physically
// cannot be split. Nothing is therefore buffered across transfers: a malformed transfer is
// dropped whole and the next one starts clean, which makes a persistent desync structurally
// impossible rather than something to recover from.
//
// Parsing a transfer as a SEQUENCE of frames rather than assuming exactly one is deliberate:
// Service sends one frame per write today, but nothing in the wire format forbids coalescing,
// and tolerating it costs a loop.
// ---------------------------------------------------------------------------------------------

static bool send_frame(uint8_t id, const void *payload, uint16_t payload_size)
{
    uint8_t frame[AURIS_FRAME_MAX_SIZE];
    frame[0] = id;
    if (payload_size > 0)
    {
        memcpy(frame + AURIS_FRAME_HEADER_SIZE, payload, payload_size);
    }

    // Never padded to the max transfer size — always exactly header + payload
    // (src/Auris.Service/CLAUDE.md §16.1).
    return auris_link_send(frame, (uint16_t)(AURIS_FRAME_HEADER_SIZE + payload_size));
}

// Service->Pod payload sizes, keyed by message ID — used to find each frame's end within a
// transfer, and to reject anything that isn't a catalog message.
static bool s2p_payload_size(uint8_t id, uint16_t *out_size)
{
    switch (id)
    {
    case AURIS_MSG_HANDSHAKE_REQUEST:
        *out_size = AURIS_MSG_HANDSHAKE_REQUEST_PAYLOAD_SIZE;
        return true;
    case AURIS_MSG_STATE_SYNC:
        *out_size = AURIS_MSG_STATE_SYNC_PAYLOAD_SIZE;
        return true;
    case AURIS_MSG_SET_VOLUME:
        *out_size = AURIS_MSG_SET_VOLUME_PAYLOAD_SIZE;
        return true;
    case AURIS_MSG_SET_MUTE:
        *out_size = AURIS_MSG_SET_MUTE_PAYLOAD_SIZE;
        return true;
    case AURIS_MSG_HANDSHAKE_REJECTED:
        *out_size = AURIS_MSG_HANDSHAKE_REJECTED_PAYLOAD_SIZE;
        return true;
    case AURIS_MSG_AUDIO_NAME:
        *out_size = AURIS_MSG_AUDIO_NAME_PAYLOAD_SIZE;
        return true;
    case AURIS_MSG_SERVICE_STOPPING:
        *out_size = AURIS_MSG_SERVICE_STOPPING_PAYLOAD_SIZE;
        return true;
    default:
        return false;
    }
}

static void handle_frame(pod_state_t *state, uint8_t id, const uint8_t *payload)
{
    switch (id)
    {
    case AURIS_MSG_HANDSHAKE_REQUEST:
    {
        // A HandshakeRequest starts a new session, so anything still queued belongs to the
        // previous one and is stale by definition. Flushing first is not just tidiness: the Pod
        // keeps producing intent frames whenever its link is active, and a host that went away
        // without sending ServiceStopping (a crash, a kill) leaves no signal to stop — USB raises
        // no bus reset merely because a handle closed. The queue then fills, and without this
        // flush the drop-when-full policy would discard the Handshake reply itself behind a
        // backlog of stale deltas, leaving Service to time the handshake out forever.
        // Hardware-confirmed failure, 2026-09-18.
        auris_link_flush_tx();

        // Service always initiates; Pod only ever answers (src/Auris.Service/CLAUDE.md §16.2).
        auris_handshake_t reply = {
            .protocol_version = AURIS_PROTOCOL_VERSION,
            .firmware_version = {.major = AURIS_POD_FIRMWARE_MAJOR,
                                 .minor = AURIS_POD_FIRMWARE_MINOR,
                                 .patch = AURIS_POD_FIRMWARE_PATCH},
        };
        send_frame(AURIS_MSG_HANDSHAKE, &reply, AURIS_MSG_HANDSHAKE_PAYLOAD_SIZE);
        pod_state_set_link(state, POD_LINK_ACTIVE);
        break;
    }

    case AURIS_MSG_STATE_SYNC:
    {
        auris_state_sync_t sync;
        memcpy(&sync, payload, sizeof(sync));
        pod_state_apply_sync(state, sync.volume, sync.muted);
        break;
    }

    case AURIS_MSG_SET_VOLUME:
    {
        auris_set_volume_t msg;
        memcpy(&msg, payload, sizeof(msg));
        pod_state_set_volume(state, msg.volume);
        break;
    }

    case AURIS_MSG_SET_MUTE:
    {
        auris_set_mute_t msg;
        memcpy(&msg, payload, sizeof(msg));
        pod_state_set_muted(state, msg.muted);
        break;
    }

    case AURIS_MSG_HANDSHAKE_REJECTED:
        // No UI to reflect "incompatible firmware" onto yet (Pod CLAUDE.md §4.5/§8, open) — stop
        // the simulated interaction traffic until a fresh HandshakeRequest re-arms the link.
        pod_state_set_link(state, POD_LINK_REJECTED);
        break;

    case AURIS_MSG_AUDIO_NAME:
        // Nothing to display yet (no UI in this build) — accepted and dropped.
        break;

    case AURIS_MSG_SERVICE_STOPPING:
        pod_state_set_link(state, POD_LINK_WAITING_HANDSHAKE);
        break;

    default:
        break;
    }
}

// Called from the transport for each completed Control-channel transfer, inside tud_task() on
// Core 0 — the same context everything else here runs in.
static void on_control_transfer(const uint8_t *data, uint32_t len, void *ctx)
{
    pod_state_t *state = (pod_state_t *)ctx;

    uint32_t offset = 0;
    while (offset + AURIS_FRAME_HEADER_SIZE <= len)
    {
        uint8_t id = data[offset];

        uint16_t payload_size;
        if (!s2p_payload_size(id, &payload_size))
        {
            break; // not a catalog message — discard the rest of this transfer
        }

        uint32_t frame_size = AURIS_FRAME_HEADER_SIZE + payload_size;
        if (offset + frame_size > len)
        {
            break; // truncated frame — a whole frame always fits in one transfer, so this is junk
        }

        handle_frame(state, id, data + offset + AURIS_FRAME_HEADER_SIZE);
        offset += frame_size;
    }
}

void control_link_init(pod_state_t *state)
{
    auris_link_set_rx_handler(on_control_transfer, state);
}

void control_link_poll(pod_state_t *state)
{
    (void)state;

    pod_intent_event_t intent;
    while (event_ring_pop(&g_intent_ring, &intent))
    {
        switch ((pod_intent_kind_t)intent.kind)
        {
        case POD_INTENT_CHANGE_START:
            send_frame(AURIS_MSG_CHANGE_START, NULL, 0);
            break;

        case POD_INTENT_VOLUME_DELTA:
        {
            auris_volume_changed_t msg = {.volume = intent.value};
            send_frame(AURIS_MSG_VOLUME_CHANGED, &msg, AURIS_MSG_VOLUME_CHANGED_PAYLOAD_SIZE);
            break;
        }

        case POD_INTENT_MUTE_DELTA:
        {
            auris_mute_toggled_t msg = {.muted = (uint8_t)intent.value};
            send_frame(AURIS_MSG_MUTE_TOGGLED, &msg, AURIS_MSG_MUTE_TOGGLED_PAYLOAD_SIZE);
            break;
        }

        case POD_INTENT_CHANGE_END:
            send_frame(AURIS_MSG_CHANGE_END, NULL, 0);
            break;
        }
    }
}
