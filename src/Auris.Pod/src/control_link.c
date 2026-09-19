#include "control_link.h"

#include <string.h>

#include "pico/time.h"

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

// ---------------------------------------------------------------------------------------------
// Bracket state, seen from Core 0
//
// Core 0 knows a bracket is open because it is the one putting ChangeStart and ChangeEnd on the
// wire. That is enough to enforce two things the Pod must not depend on Service for.
// ---------------------------------------------------------------------------------------------

static bool s_bracket_open;

// Set when Core 0 closes a bracket itself (availability lost mid-gesture). Core 1 is still
// running that gesture and will keep pushing deltas and its own ChangeEnd; those belong to a
// bracket that is already closed on the wire, so they are swallowed until the next ChangeStart.
static bool s_swallow_until_change_start;

// Deadline for Service's post-ChangeEnd resync, after which the Pod asks for one.
static bool s_resync_armed;
static absolute_time_t s_resync_deadline;

// Must exceed Service's change-timeout-ms (src/Auris.Service/CLAUDE.md §3.8.1, default 1500ms):
// if a ChangeEnd is lost, Service only lifts suppression on that sliding timeout, so asking
// sooner would interrupt a Service that is still legitimately quiet. NOTE this is a constant
// against a value that is runtime-configurable on the Service side — raising change-timeout-ms
// above this makes the Pod ask early. Nothing on the wire carries it today.
#define POD_RESYNC_TIMEOUT_MS 2000

static void resync_disarm(void)
{
    s_resync_armed = false;
}

static void resync_arm(void)
{
    s_resync_armed = true;
    s_resync_deadline = make_timeout_time_ms(POD_RESYNC_TIMEOUT_MS);
}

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

// Hands an injected intent to Core 1, which replays it through the same path real touch uses.
// Dropped when the Pod isn't controllable: a Pod that is orphaned, has no present audio
// endpoint, or hasn't been told where it stands yet must not emit intent, and injection is not
// a way around that rule (src/Auris.Service/CLAUDE.md §6.2/§6.5).
static void push_injection(const pod_state_t *state, pod_inject_kind_t kind, uint16_t value)
{
    if (!pod_state_is_controllable(state))
    {
        return;
    }

    pod_inject_event_t event = {.kind = (uint8_t)kind, .value = value};
    (void)event_ring_push(&g_inject_ring, &event);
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

        // A sync arrived, so whatever the Pod was waiting for it has now got.
        resync_disarm();

        if (!s_bracket_open)
        {
            pod_state_apply_sync(state, sync.volume, sync.muted, sync.flags);
            break;
        }

        // Mid-gesture. Service suppresses its echo for the duration of a bracket
        // (src/Auris.Service/CLAUDE.md §3.6), but it cannot suppress a frame it dispatched a
        // moment before the ChangeStart reached it — the decision and the in-flight frame are
        // separated by the link itself, so that window cannot be closed from the Service side at
        // all. The Pod therefore enforces this rather than trusting it, which also covers a
        // Service that echoes by mistake. Service's suppression remains worthwhile as traffic
        // control on a 1 ms endpoint; it is no longer load-bearing for correctness.
        //
        // Volume and mute are dropped: they would fight the gesture in progress, and Service's
        // own resync supersedes them the moment the bracket closes. The flags are kept, because
        // they say whether there is any live counterpart to act on.
        pod_state_apply_sync_flags_only(state, sync.flags);

        // Availability lost mid-gesture. Close the bracket on the wire rather than abandoning
        // it: leaving it open would strand Service's bracket state machine until its own
        // change-timeout-ms expires, for a gesture that is already over.
        if (!pod_state_is_controllable(state))
        {
            send_frame(AURIS_MSG_CHANGE_END, NULL, 0);
            s_bracket_open = false;
            s_swallow_until_change_start = true;
            resync_disarm(); // nothing to resync to
        }
        break;
    }

    // SetVolume/SetMute are the debug-injection pair (src/Auris.Service/CLAUDE.md §16.1): they
    // mean "act as though the user just did this on the display", not "here is new truth". Real
    // audio-endpoint changes always reach the Pod as a whole StateSync and never as one of
    // these. So they must NOT write the mirror — they produce a full outbound bracket, and the
    // value stays provisional until a StateSync confirms it, exactly like a real touch
    // (root CLAUDE.md §5.1). Answering them on Core 0 would be shorter and would bypass both
    // the intent ring and the widget that has to move; see ipc/events.h.
    case AURIS_MSG_SET_VOLUME:
    {
        auris_set_volume_t msg;
        memcpy(&msg, payload, sizeof(msg));
        push_injection(state, POD_INJECT_VOLUME, msg.volume);
        break;
    }

    case AURIS_MSG_SET_MUTE:
    {
        auris_set_mute_t msg;
        memcpy(&msg, payload, sizeof(msg));
        push_injection(state, POD_INJECT_MUTE, msg.muted);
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

// How long a frame may sit in flight before the Pod concludes nobody is reading it. Core 0 is
// woken at least every POD_WATCHDOG_NUDGE_MS (500 ms) even when idle, so this is checked often
// enough without any timer of its own. Long enough that no plausible host-side scheduling
// hiccup trips it; short enough that the next interaction after Service dies is visibly
// answered rather than silently lost.
#define SERVICE_STALL_TIMEOUT_MS 1000

// Lazy detection of a Service that was killed without sending ServiceStopping
// (src/Auris.Service/CLAUDE.md §16.5). It rides entirely on traffic the Pod was sending anyway:
// when no host read is pending there is no IN token, so the frame never completes. The accepted
// trade is that an untouched Pod cannot notice at all — there is no periodic Service->Pod
// traffic anywhere in this design (root CLAUDE.md §4.1), so the state is only guaranteed fresh
// at the moment of the next interaction.
static void check_service_alive(pod_state_t *state)
{
    if (state->link_state != POD_LINK_ACTIVE)
    {
        return;
    }

    if (auris_link_tx_stall_ms() < SERVICE_STALL_TIMEOUT_MS)
    {
        return;
    }

    // Everything queued was addressed to a Service that is gone. Dropping it now is what keeps
    // the queue from filling with frames nobody will ever read — the backlog that cost a
    // Handshake reply on 2026-09-18 (Pod CLAUDE.md §2.4).
    auris_link_flush_tx();
    pod_state_set_link(state, POD_LINK_SERVICE_UNAVAILABLE);
}

// Service normally answers every ChangeEnd with one StateSync. If that never arrives the mirror
// is stale with nothing left to correct it, and the Pod would go on re-asking from a stale base
// forever. Asked once, not repeatedly: if Service is gone rather than merely having lost a
// frame, this request is itself traffic that will stall, and §16.5's detection handles it.
static void check_resync_due(pod_state_t *state)
{
    if (!s_resync_armed || state->link_state != POD_LINK_ACTIVE)
    {
        return;
    }

    if (absolute_time_diff_us(get_absolute_time(), s_resync_deadline) > 0)
    {
        return;
    }

    resync_disarm();
    send_frame(AURIS_MSG_RESYNC_REQUEST, NULL, 0);
}

void control_link_poll(pod_state_t *state)
{
    check_service_alive(state);
    check_resync_due(state);

    pod_intent_event_t intent;
    while (event_ring_pop(&g_intent_ring, &intent))
    {
        // Always drained, even when there is nobody to send to — leaving intents in the ring
        // would only stall Core 1 behind a full ring and deliver them, stale, to whatever
        // session comes next. Core 1 stops producing once it sees a non-controllable snapshot;
        // this covers the few already in flight when that snapshot was published.
        if (state->link_state != POD_LINK_ACTIVE)
        {
            continue;
        }

        // Everything from a bracket Core 0 already closed on the wire (availability lost
        // mid-gesture) is discarded until Core 1 starts a fresh one, so no delta ever appears
        // outside a bracket and no second ChangeEnd is sent.
        if (s_swallow_until_change_start && (pod_intent_kind_t)intent.kind != POD_INTENT_CHANGE_START)
        {
            continue;
        }
        s_swallow_until_change_start = false;

        switch ((pod_intent_kind_t)intent.kind)
        {
        case POD_INTENT_CHANGE_START:
            // A new gesture supersedes any resync still being waited for: asking now would land
            // the answer mid-bracket, where it would only be filtered out again. The filter
            // above still covers the race where the request went out microseconds earlier.
            resync_disarm();
            s_bracket_open = true;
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
            s_bracket_open = false;
            send_frame(AURIS_MSG_CHANGE_END, NULL, 0);
            resync_arm();
            break;
        }
    }
}
