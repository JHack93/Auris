#include "control_link.h"

#include <string.h>

#include "pico/bootrom.h"
#include "pico/time.h"
#include "tusb.h"

#include "auris_link.h"
#include "auris_protocol.h"
#include "bulk_transfer.h"
#ifdef POD_DEV_TOOLS
#include "ipc/diag_mailbox.h"
#endif
#include "ipc/events.h"
#include "ipc/rings.h"
#include "pod_image.h"
#include "pod_power.h"
#include "pod_version.h"
#include "temp_monitor.h"
#include "tunables.h"
#include "usb_bus_probe.h"
#include "watchdog.h"

// rom_reset_usb_boot's disable mask: bit 0 turns off the loader's mass-storage interface.
#define LOADER_DISABLE_MSD 0x01u

// ---------------------------------------------------------------------------------------------
// Framing
//
// One Interrupt transfer carries one or more WHOLE frames; a frame never spans two transfers.
// USB preserves transfer boundaries end to end, and every frame in the catalog is at most 26
// bytes against a 64-byte max packet (docs/service/16-pod-protocol.md §16.1), so a frame physically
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
// What the open bracket edits (pod_bracket_kind_t), from Core 1's ChangeStart intent. Decides which
// field of a mid-bracket StateSync is kept (docs/pod/02-usb-transport.md §2.7).
static uint8_t s_bracket_kind;

// Set when Core 0 closes a bracket itself (availability lost mid-gesture). Core 1 is still
// running that gesture and will keep pushing deltas and its own ChangeEnd; those belong to a
// bracket that is already closed on the wire, so they are swallowed until the next ChangeStart.
static bool s_swallow_until_change_start;

// The resync recovery runs in two timed phases (docs/pod/02-usb-transport.md §2.8), not one:
//
//   WAIT_RESYNC  - armed on ChangeEnd. Waiting for Service's own post-ChangeEnd StateSync. On
//                  expiry the Pod asks directly.
//   WAIT_ANSWER  - armed when that request goes out. Waiting for the answer to the direct
//                  question. On expiry the Pod stops trusting its mirror: UNANSWERED.
//
// They are cancelled by different things, which is the whole reason they are separate phases. A
// new ChangeStart cancels WAIT_RESYNC, because that wait exists only so the Pod does not
// interrupt a Service that is correctly still quiet, and a fresh gesture will re-arm it anyway.
// It does NOT cancel WAIT_ANSWER: by then a direct question is outstanding, and "is Service
// answering at all?" is a question about the link, not about the gesture that prompted it.
// Cancelling it there would mean a user who keeps adjusting every couple of seconds could never
// find out that nothing they do is landing — and now that the display holds their value instead
// of snapping back, nothing else would tell them either.
// Both waits are keyed on DELIVERY, not on a worst case (docs/pod/02-usb-transport.md §2.8). Nothing is expected of Service
// until the frame that prompts it has actually reached the host, and on this transport delivery
// is observable: a completed transfer means the host took the bytes, because a host with no read
// pending gets no IN token and the transfer simply never completes. So each phase first waits for
// the queue to drain, and only then starts a short grace.
//
// The payoff is that the common path stops paying for the rare one. The seconds-long wait exists
// for a ChangeEnd Service never received, where Service will not speak until its own
// change-timeout-ms elapses; once the ChangeEnd is known delivered, that number is irrelevant and
// a resync is due immediately. An undelivered frame is not this code's problem at all — it is the
// stall detector's, by construction, which also means "alive but not answering" and "gone" can no
// longer be confused by picking two timeout values badly.
typedef enum
{
    RESYNC_PHASE_IDLE = 0,
    RESYNC_PHASE_WAIT_RESYNC,
    RESYNC_PHASE_WAIT_ANSWER,
} resync_phase_t;

static resync_phase_t s_resync_phase;
static absolute_time_t s_resync_deadline;
// True while the prompting frame is still queued: the grace has not started counting yet.
static bool s_resync_await_delivery;

static void resync_disarm(void)
{
    s_resync_phase = RESYNC_PHASE_IDLE;
    s_resync_await_delivery = false;
}

static void resync_arm(bool change_end_delivered)
{
    // An outstanding direct question keeps its own deadline. Re-arming over it would restart the
    // clock from the beginning on every gesture, so a user adjusting steadily would defer the
    // verdict indefinitely and never learn that nothing is landing — the very failure exempting
    // ChangeStart was meant to prevent, reached through ChangeEnd instead. Observed on hardware
    // 2026-09-19: a question due at 8.8 s was pushed to 12.0 s by one intervening bracket, and
    // only landed at all because a long bracket happened to outlast the wait.
    //
    // Nothing is lost by not re-arming: the answer to the outstanding question is a StateSync,
    // which confirms the newest gesture too, since Service always reports the settled value.
    if (s_resync_phase == RESYNC_PHASE_WAIT_ANSWER)
    {
        return;
    }

    s_resync_phase = RESYNC_PHASE_WAIT_RESYNC;

    if (change_end_delivered)
    {
        // Service has the ChangeEnd, so it owes a resync now — wait only the short grace, and
        // only from the moment the frame actually clears the queue.
        s_resync_await_delivery = true;
        return;
    }

    // The ChangeEnd never left: our own TX queue dropped it (docs/pod/02-usb-transport.md §2.4). This is the one case where
    // Service genuinely has nothing to answer, because it does not know the gesture ended — it
    // will only lift suppression on its own change-timeout-ms, so the Pod has to wait that out.
    // The paired-setting relationship in docs/pod/09-runtime-tunables.md §9 applies here and nowhere else now.
    s_resync_await_delivery = false;
    s_resync_deadline = make_timeout_time_ms(pod_tunables()->resync_timeout_ms);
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
    // (docs/service/16-pod-protocol.md §16.1).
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
    case AURIS_MSG_POD_NAME:
        *out_size = AURIS_MSG_POD_NAME_PAYLOAD_SIZE;
        return true;
    case AURIS_MSG_ENTER_LOADER:
        *out_size = AURIS_MSG_ENTER_LOADER_PAYLOAD_SIZE;
        return true;
    default:
        return false;
    }
}

// Hands an injected intent to Core 1, which replays it through the same path real touch uses.
// Dropped when the Pod isn't controllable: a Pod that is orphaned, has no present audio
// endpoint, or hasn't been told where it stands yet must not emit intent, and injection is not
// a way around that rule (docs/service/06-entity-lifecycle.md §6.2/§6.5). Developer tools only.
#ifdef POD_DEV_TOOLS
// Telemetry for the dev-tools page (ipc/diag_mailbox.h), recorded while pod_diag_recording() says so.
//
// Inbound frames are counted here rather than in the transport because this is where a frame is
// known to be a catalog message: bytes that failed the ID lookup were never a frame at all, and
// counting them would make a desync look like traffic.
static uint32_t s_rx_count;
static uint32_t s_last_rx_ms;
static uint8_t s_last_rx_id;

// The rings' high-water marks, both taken on this core so Core 1's push carries no telemetry: the
// inject ring's right after this core pushes into it, the intent ring's as this core starts
// draining it, which is when its backlog is deepest. Instantaneous occupancy cannot answer
// docs/pod/03-multicore.md §3.5's question — a ring that fills to 12 and drains between two
// refreshes reads 0 on both, which is exactly what the campaign's Phase 5 saw at load. Either
// reading can understate a true peak by a push racing it, never overstate one: the conservative
// direction for a number used to argue a ring has headroom.
static uint16_t s_intent_peak;
static uint16_t s_inject_peak;

// Lost pushes are counted inside each ring by its producer, Core 1 for the intent ring, so Reset
// cannot zero them from here without a second writer. It moves this baseline instead.
static uint32_t s_ring_dropped_base;

// GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8): see pod_diag_event_t.
typedef struct
{
    uint16_t changes_sent;
    uint16_t link;
    uint16_t suspended;
    uint16_t transfer;
    uint16_t unanswered;
    uint16_t swallowed;
} intent_probe_t;
static intent_probe_t s_intent_probe;
#define INTENT_PROBE(field)                       \
    do                                            \
    {                                             \
        if (s_intent_probe.field < UINT16_MAX)    \
        {                                         \
            s_intent_probe.field++;               \
        }                                         \
    } while (0)

static void note_peak(uint16_t *peak, const event_ring_t *ring)
{
    if (!pod_diag_recording())
    {
        return;
    }
    const uint16_t used = event_ring_used(ring);
    if (used > *peak)
    {
        *peak = used;
    }
}

static void push_injection(const pod_state_t *state, pod_inject_kind_t kind, uint16_t value)
{
    if (!pod_state_is_controllable(state))
    {
        return;
    }

    pod_inject_event_t event = {.kind = (uint8_t)kind, .value = value};
    if (event_ring_push(&g_inject_ring, &event))
    {
        note_peak(&s_inject_peak, &g_inject_ring);
    }
}
#endif

// Set by a StateSync, acted on by control_link_poll (pod_image.h).
static bool s_confirm_due;

static void handle_frame(pod_state_t *state, uint8_t id, const uint8_t *payload)
{
#ifdef POD_DEV_TOOLS
    if (pod_diag_recording())
    {
        s_rx_count++;
        s_last_rx_ms = to_ms_since_boot(get_absolute_time());
        s_last_rx_id = id;
    }
#endif

    // On the way into the loader nothing Service says can change anything any more, and a
    // HandshakeRequest in particular must not bring the link back to ACTIVE under the updating
    // screen.
    if (state->link_state == POD_LINK_UPDATING)
    {
        return;
    }

    switch (id)
    {
    // Firmware update (docs/pod/10-firmware-update.md §10.2). Handled in every link state, REJECTED included: an
    // incompatible Pod is precisely one Service needs to update, which is why the message is
    // pinned and never depends on the session's protocol_version (docs/root/05-interoperability.md §5.7).
    case AURIS_MSG_ENTER_LOADER:
        // Close a gesture on the wire, as enter_unanswered does, so Service's bracket state is not
        // left open for the few milliseconds before the Pod leaves the bus.
        if (s_bracket_open)
        {
            send_frame(AURIS_MSG_CHANGE_END, NULL, 0);
            s_bracket_open = false;
        }
        s_swallow_until_change_start = true;
        resync_disarm();
        // Core 1 sees this, draws the updating screen and answers POD_INTENT_LOADER_READY;
        // control_link_poll takes it from there.
        pod_state_set_link(state, POD_LINK_UPDATING);
        break;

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

#ifdef POD_DEV_TOOLS
        // Same boundary, same reasoning as the flush: drops charged to the session that produced
        // them. The since-boot total deliberately keeps running underneath (auris_link.h) — a
        // dying host's drops are only ever read after the next session opens, so zeroing the only
        // copy here would erase them at the moment someone finally looks.
        auris_link_tx_dropped_begin_session();
#endif

        // A HandshakeRequest is evidence that the session any gesture in flight was addressed to
        // is OVER. The only realistic way one arrives mid-bracket is that the previous Service
        // died, the Pod has not noticed yet (detection is lazy, docs/service/16-pod-protocol.md §16.5), and a new Service has
        // introduced itself in the gap — so the deltas the user is still producing were already
        // going nowhere. There is nothing worth carrying across.
        //
        // Unlike the availability-lost and UNANSWERED paths, NO ChangeEnd is sent. Those close a
        // bracket the *same* Service opened and would otherwise strand its state machine. Here the
        // new Service never saw the ChangeStart, so an unmatched ChangeEnd would be the same
        // defect as the unmatched deltas, only tidier-looking. Close it internally and stay quiet.
        //
        // Hardware-confirmed 2026-09-19: without this, four deltas and a ChangeEnd from the old
        // session landed in the new one, whose ChangeStart was never sent — the one path in this
        // file that broke "no delta ever appears outside a bracket".
        s_bracket_open = false;
        s_swallow_until_change_start = true;
        resync_disarm();
        // A transfer in progress belonged to that session too.
        bulk_transfer_abort();

        // Service always initiates; Pod only ever answers (docs/service/16-pod-protocol.md §16.2).
        auris_handshake_t reply = {
            .protocol_version = AURIS_PROTOCOL_VERSION,
            .firmware_version = {.major = AURIS_POD_FIRMWARE_MAJOR,
                                 .minor = AURIS_POD_FIRMWARE_MINOR,
                                 .patch = AURIS_POD_FIRMWARE_PATCH},
            // What Service gates its developer commands and firmware offers on (docs/root/05-interoperability.md §5.7).
            .build_type = POD_BUILD_TYPE_ID,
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

        // Service accepted the handshake: on a trial boot after an update, this image works and
        // keeps itself (pod_image.h). Done from the poll, outside tud_task(), like every other
        // flash write here.
        s_confirm_due = true;

        if (!s_bracket_open)
        {
            pod_state_apply_sync(state, sync.volume, sync.muted, sync.flags);
            break;
        }

        // Mid-gesture. Service suppresses its echo for the duration of a bracket
        // (docs/service/03-macro-architecture.md §3.6), but it cannot suppress a frame it dispatched a
        // moment before the ChangeStart reached it — the decision and the in-flight frame are
        // separated by the link itself, so that window cannot be closed from the Service side at
        // all. The Pod therefore enforces this rather than trusting it, which also covers a
        // Service that echoes by mistake. Service's suppression remains worthwhile as traffic
        // control on a 1 ms endpoint; it is no longer load-bearing for correctness.
        //
        // The field the gesture edits is dropped: it would fight the finger, and Service's own
        // resync supersedes it the moment the bracket closes. The other field is kept, so a mute
        // made elsewhere shows during a volume drag and a volume change during a mute tap; Service
        // forwards such changes mid-bracket for exactly this (docs/service/03-macro-architecture.md
        // §3.6). The flags are always kept, because they say whether there is any live counterpart
        // to act on. A bracket of unknown kind keeps neither value.
        switch ((pod_bracket_kind_t)s_bracket_kind)
        {
        case POD_BRACKET_VOLUME:
            pod_state_apply_sync_muted_only(state, sync.muted, sync.flags);
            break;
        case POD_BRACKET_MUTE:
            pod_state_apply_sync_volume_only(state, sync.volume, sync.flags);
            break;
        default:
            pod_state_apply_sync_flags_only(state, sync.flags);
            break;
        }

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

    // SetVolume/SetMute are the debug-injection pair (docs/service/16-pod-protocol.md §16.1): they
    // mean "act as though the user just did this on the display", not "here is new truth". Real
    // audio-endpoint changes always reach the Pod as a whole StateSync and never as one of
    // these. So they must NOT write the mirror — they produce a full outbound bracket, and the
    // value stays provisional until a StateSync confirms it, exactly like a real touch
    // (docs/root/05-interoperability.md §5.1). Answering them on Core 0 would be shorter and would bypass both
    // the intent ring and the widget that has to move; see ipc/events.h.
    // Developer tools only: a Release Pod drops them, and Service never sends them to one
    // (docs/service/16-pod-protocol.md §16.1).
#ifdef POD_DEV_TOOLS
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
#endif

    case AURIS_MSG_HANDSHAKE_REJECTED:
    {
        // Sticky until a fresh HandshakeRequest; the expected version says which side to update
        // (docs/service/16-pod-protocol.md §16.2).
        auris_handshake_rejected_t msg;
        memcpy(&msg, payload, sizeof(msg));
        pod_state_set_rejected(state, msg.expected_protocol_version);
        break;
    }

    case AURIS_MSG_AUDIO_NAME:
    {
        auris_audio_name_t msg;
        memcpy(&msg, payload, sizeof(msg));
        // Straight into the mirror and on to Core 1. Nothing is emitted in response — an
        // AudioName is Service telling the Pod what it is driving, not a question (docs/service/03-macro-architecture.md §3.6's
        // no-echo rule covers every inbound frame, not only StateSync).
        pod_state_apply_audio_name(state, msg.flow, msg.alias);
        break;
    }

    case AURIS_MSG_SERVICE_STOPPING:
        pod_state_set_link(state, POD_LINK_WAITING_HANDSHAKE);
        break;

    case AURIS_MSG_POD_NAME:
    {
        auris_pod_name_t msg;
        memcpy(&msg, payload, sizeof(msg));
        // Like AudioName: Service stating a fact, answered with nothing (docs/service/03-macro-architecture.md §3.6's no-echo rule).
        pod_state_apply_pod_name(state, msg.name);
        break;
    }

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

// The state TinyUSB's bus callbacks act on. They take no context argument, so it is kept here.
static pod_state_t *s_state;

void control_link_init(pod_state_t *state)
{
    s_state = state;
    auris_link_set_rx_handler(on_control_transfer, state);
    bulk_transfer_init(state);
}

void control_link_on_transfer_begin(void)
{
    // No ChangeEnd: Service closes its side of the bracket when it sends the header, and ignores the
    // control channel until the transfer ends. Core 1's remaining frames of the gesture are swallowed.
    s_bracket_open = false;
    s_swallow_until_change_start = true;
    resync_disarm();
}

void control_link_on_transfer_end(bool replied)
{
    if (replied)
    {
        // The reply is delivered — the same footing as a delivered ChangeEnd: the StateSync is owed
        // now, so only the short grace, counted from here.
        s_resync_phase = RESYNC_PHASE_WAIT_RESYNC;
        s_resync_await_delivery = false;
        s_resync_deadline = make_timeout_time_ms(pod_tunables()->resync_grace_ms);
        return;
    }
    // The transfer failed: ask now. A request that could not be queued is retried by the first
    // check_resync_due, which finds this phase already expired.
    if (send_frame(AURIS_MSG_RESYNC_REQUEST, NULL, 0))
    {
        s_resync_phase = RESYNC_PHASE_WAIT_ANSWER;
        s_resync_await_delivery = true;
        return;
    }
    s_resync_phase = RESYNC_PHASE_WAIT_RESYNC;
    s_resync_await_delivery = false;
    s_resync_deadline = get_absolute_time();
}

// ---------------------------------------------------------------------------------------------
// Bus events (docs/pod/02-usb-transport.md §2.7), all called from tud_task() on Core 0.
//
// What Windows does, measured on hardware 2026-10-01 (usb_bus_probe.h):
//   - device disabled in Device Manager: suspend; re-enabled: a new mount, with no resume and no
//     unmount in between, and Service starts a new session with a HandshakeRequest;
//   - PC sleep (S3): suspend; wake: resume, with no new mount, and Service carries on with the same
//     session and sends nothing.
//
// So a suspend means "the host is not there right now", not "the session is over", and it is kept
// as a flag beside the link state rather than in it. A new mount is a session boundary.
// ---------------------------------------------------------------------------------------------

// Closes an open gesture on the Pod's side only, and swallows what Core 1 still sends of it. No
// ChangeEnd: nothing can be queued while the bus is suspended or before a new session's handshake
// (tud_ready() is false), and Service closes its own side on change-timeout-ms, as for any lost
// ChangeEnd (docs/service/16-pod-protocol.md §16.3).
static void abandon_gesture(void)
{
    if (s_bracket_open)
    {
        s_bracket_open = false;
        s_swallow_until_change_start = true;
    }
    resync_disarm();
}

void tud_suspend_cb(bool remote_wakeup_en)
{
    (void)remote_wakeup_en; // the Pod never asks the host for remote wakeup
#ifdef POD_DEV_TOOLS
    usb_bus_probe_record(USB_BUS_EVENT_SUSPEND);
#endif
    abandon_gesture();
    pod_state_set_bus_suspended(s_state, 1);
}

void tud_resume_cb(void)
{
#ifdef POD_DEV_TOOLS
    usb_bus_probe_record(USB_BUS_EVENT_RESUME);
#endif
    // A frame in flight at the suspend could not complete while the host slept; that time must not
    // count towards the stall detector, or every wake would read as a dead Service.
    auris_link_restart_stall_clock();
    // Before the publish below: Core 1 wakes the panel and touch as soon as it reads it, and that
    // must run at the full clock (pod_power.h).
    pod_power_full_speed();
    // Same session, same values: nothing changes on the PC while it sleeps, and what changes on
    // wake Service pushes as usual. Nothing to ask for.
    pod_state_set_bus_suspended(s_state, 0);
}

void tud_mount_cb(void)
{
#ifdef POD_DEV_TOOLS
    usb_bus_probe_record(USB_BUS_EVENT_MOUNT);
#endif
    // A device re-enabled after a suspend mounts with no resume, so this ends a suspend too.
    pod_power_full_speed();
    pod_state_set_bus_suspended(s_state, 0);
    // A mount after the first one means the host set the device up again (re-enabled, or a port
    // reset), so the previous session's Service handle is gone. Waiting for the new session's
    // HandshakeRequest, which always follows a mount, rather than carrying the old one's pairing
    // and values into it. At boot the link is already waiting, and this changes nothing.
    // UPDATING is left alone: the Pod enters the loader whatever the bus does meanwhile.
    if (s_state->link_state != POD_LINK_WAITING_HANDSHAKE && s_state->link_state != POD_LINK_UPDATING)
    {
        abandon_gesture();
        pod_state_set_link(s_state, POD_LINK_WAITING_HANDSHAKE);
    }
}

void tud_umount_cb(void)
{
#ifdef POD_DEV_TOOLS
    usb_bus_probe_record(USB_BUS_EVENT_UNMOUNT);
#endif
    // The host is gone and the next mount starts a new session. Rare on a bus-powered device, which
    // usually loses power along with the host.
    abandon_gesture();
    if (s_state->link_state != POD_LINK_UPDATING)
    {
        pod_state_set_link(s_state, POD_LINK_WAITING_HANDSHAKE);
    }
}

// Lazy detection of a Service that was killed without sending ServiceStopping
// (docs/service/16-pod-protocol.md §16.5). It rides entirely on traffic the Pod was sending anyway:
// when no host read is pending there is no IN token, so the frame never completes. The accepted
// trade is that an untouched Pod cannot notice at all — there is no periodic Service->Pod
// traffic anywhere in this design (root CLAUDE.md §4.1), so the state is only guaranteed fresh
// at the moment of the next interaction.
// Set when a stall verdict leaves a frame in flight; see check_reconnect_due.
static bool s_reconnect_watch;

static void check_service_alive(pod_state_t *state)
{
    // A suspended bus completes nothing, so a stall then says nothing about Service (docs/pod/02-usb-transport.md §2.7); the
    // clock restarts on resume.
    if (state->link_state != POD_LINK_ACTIVE || state->bus_suspended)
    {
        return;
    }

    // Core 0 is woken at least every 500 ms by the watchdog nudge (docs/pod/03-multicore.md §3.4) even when idle, so this
    // is checked often enough without needing a timer of its own.
    if (auris_link_tx_stall_ms() < pod_tunables()->service_stall_timeout_ms)
    {
        return;
    }

    // Everything queued was addressed to a Service that is gone. Dropping it now is what keeps
    // the queue from filling with frames nobody will ever read — the backlog that cost a
    // Handshake reply on 2026-09-18 (docs/pod/02-usb-transport.md §2.4).
    auris_link_flush_tx();
    pod_state_set_link(state, POD_LINK_SERVICE_UNAVAILABLE);
    s_reconnect_watch = true;
}

// The frame the stall verdict gave up on is still in flight (auris_link_flush_tx keeps it). If it
// completes after all, a host is reading again: a Service that only paused, or a new one already
// opening a session. Either way one ReconnectRequest asks for a fresh session (docs/pod/02-usb-transport.md §2.7);
// a new Service drops it as pre-handshake and sends its own HandshakeRequest regardless. Core 0 is
// woken by the completion itself, so this is event-driven, not a poll of Service.
static void check_reconnect_due(pod_state_t *state)
{
    if (!s_reconnect_watch || state->link_state != POD_LINK_SERVICE_UNAVAILABLE || state->bus_suspended)
    {
        return;
    }
    if (auris_link_tx_pending() > 0)
    {
        return;
    }
    s_reconnect_watch = false;
    send_frame(AURIS_MSG_RECONNECT_REQUEST, NULL, 0);
}

// Enters UNANSWERED (docs/pod/02-usb-transport.md §2.8): the Pod asked Service directly and got nothing back, so it no longer
// knows what its own controls would be editing from. The display drops the controls for a spinner
// and every touch becomes another request; recovery is an inbound StateSync and nothing else.
static void enter_unanswered(pod_state_t *state)
{
    // A bracket can still be open here — the user may have started another gesture while the
    // question was outstanding, since a new ChangeStart deliberately does not cancel the answer
    // wait. Close it on the wire rather than abandoning it, exactly as the availability-lost path
    // does: leaving it open would strand Service's bracket state machine until change-timeout-ms
    // for a gesture the Pod has already stopped showing controls for.
    if (s_bracket_open)
    {
        send_frame(AURIS_MSG_CHANGE_END, NULL, 0);
        s_bracket_open = false;
        s_swallow_until_change_start = true;
    }

    pod_state_set_sync_state(state, POD_SYNC_UNANSWERED);

    // The second request, fired on entry rather than on a timer. Its specific job is the case
    // where the FIRST one never reached the wire at all: send_frame drops the newest frame on a
    // full TX queue (docs/pod/02-usb-transport.md §2.4), and by now that queue has usually drained. Everything after this is
    // touch-driven — no heartbeat, per docs/service/16-pod-protocol.md §16.5's principle that state is guaranteed fresh at the
    // moment of interaction, not continuously.
    send_frame(AURIS_MSG_RESYNC_REQUEST, NULL, 0);
}

// The last step of EnterLoader (docs/pod/10-firmware-update.md §10.2), once Core 1 reports the updating screen fully on
// the panel: ack, let the ack reach the host, reboot into the boot ROM's USB loader. Never returns.
//
// The ack is what starts Service's update state (docs/service/23-pod-firmware-update.md §23.1), so it is given
// the chance to be delivered — the transfer completing means the host took it (see resync_phase_t).
// The wait is bounded by the stall timeout, which already means "how long a frame may sit in flight
// before nobody is reading it": a Service that stopped reading gets no ack and no wait, and the Pod
// goes to the loader anyway, where Service finds it by its serial (docs/service/23-pod-firmware-update.md §23.4).
static void enter_loader(void)
{
    if (send_frame(AURIS_MSG_ENTER_LOADER_ACK, NULL, 0))
    {
        const absolute_time_t until = make_timeout_time_ms(pod_tunables()->service_stall_timeout_ms);
        while (auris_link_tx_pending() > 0 && absolute_time_diff_us(get_absolute_time(), until) > 0)
        {
            tud_task();
            pod_watchdog_pet_core0();
        }
    }

    // Bit 0 disables the loader's mass-storage drive: nothing for the user to copy files onto or
    // for Explorer to pop up. The loader keeps the Pod's USB serial (docs/pod/10-firmware-update.md §10.2).
    rom_reset_usb_boot(0, LOADER_DISABLE_MSD);
}

// Service normally answers every ChangeEnd with one StateSync. If that never arrives the mirror
// is stale with nothing left to correct it, and the Pod would go on re-asking from a stale base
// forever. Two phases, per the comment on resync_phase_t.
static void check_resync_due(pod_state_t *state)
{
    // A suspend disarms the wait (abandon_gesture), so this is a guard rather than the mechanism.
    if (s_resync_phase == RESYNC_PHASE_IDLE || state->link_state != POD_LINK_ACTIVE || state->bus_suspended)
    {
        return;
    }

    // Nothing is owed until the prompting frame has actually reached the host. While it is still
    // queued the clock has not started; if it never gets there, the stall detector above reaches
    // its own verdict and this returns early on the link state.
    if (s_resync_await_delivery)
    {
        if (auris_link_tx_pending() > 0)
        {
            return;
        }
        s_resync_await_delivery = false;
        s_resync_deadline = make_timeout_time_ms(pod_tunables()->resync_grace_ms);
    }

    if (absolute_time_diff_us(get_absolute_time(), s_resync_deadline) > 0)
    {
        return;
    }

    if (s_resync_phase == RESYNC_PHASE_WAIT_ANSWER)
    {
        resync_disarm();
        enter_unanswered(state);
        return;
    }

    // The request must actually reach the wire before the Pod starts waiting for its answer.
    // send_frame drops the newest frame when the TX queue is full (docs/pod/02-usb-transport.md §2.4), and disarming on a
    // dropped frame would leave the Pod waiting for an answer to a question nobody was ever
    // asked — a silent hole in the one path whose whole job is recovering from silence. Staying
    // armed simply retries on the next poll.
    if (!send_frame(AURIS_MSG_RESYNC_REQUEST, NULL, 0))
    {
        return;
    }

    // Same rule for the question as for the gesture: the answer is only owed once the question
    // has been delivered.
    s_resync_phase = RESYNC_PHASE_WAIT_ANSWER;
    s_resync_await_delivery = true;
}

#ifdef POD_DEV_TOOLS
// Publishes what the dev-tools page needs from Core 0 (ipc/events.h's pod_diag_event_t). Called at
// the end of every poll, which is not a timer: Core 0 wakes on USB traffic and on the watchdog's
// 500 ms nudge (docs/pod/03-multicore.md §3.4), so this rides on wakes that already happen rather
// than adding a periodic anything (root CLAUDE.md §4.1). Whether the page is open does not matter
// here — Core 1 simply does not read it while closed — so the figures are current the moment it
// opens. Skipped entirely while recording is stopped from the page.
//
// The comparison against the last publish is what keeps an idle Pod's mailbox genuinely idle — no
// seqlock write when nothing has moved.
static void publish_diag(void)
{
    static pod_diag_event_t s_last;

    // Reset clears everything Core 0 records, each on the core that owns it (the touch counters are
    // Core 1's, and the page clears those itself). Published even while stopped, so the page shows
    // the cleared figures rather than the stale ones.
    const bool reset = pod_diag_take_reset_request();
    if (reset)
    {
        s_rx_count = 0;
        s_intent_peak = 0;
        s_inject_peak = 0;
        s_ring_dropped_base = (uint32_t)g_intent_ring.push_dropped + (uint32_t)g_inject_ring.push_dropped;
        memset(&s_intent_probe, 0, sizeof(s_intent_probe));
        auris_link_tx_dropped_reset();
        temp_monitor_reset();
        usb_bus_probe_reset();
    }
    if (!pod_diag_recording() && !reset)
    {
        return;
    }

    pod_diag_event_t diag;
    // memset before assignment, not a designated initializer: the struct has padding, and the
    // comparison below is a whole-struct memcmp that would see indeterminate padding as change.
    memset(&diag, 0, sizeof(diag));

    diag.rx_count = s_rx_count;
    diag.last_rx_ms = s_last_rx_ms;
    diag.tx_dropped = auris_link_tx_dropped();
    diag.tx_dropped_session = auris_link_tx_dropped_session();
    diag.tx_stall_ms = auris_link_tx_stall_ms();
    diag.intent_used = event_ring_used(&g_intent_ring);
    diag.inject_used = event_ring_used(&g_inject_ring);
    diag.ring_capacity = g_intent_ring.capacity;
    diag.intent_peak = s_intent_peak;
    diag.inject_peak = s_inject_peak;
    // Summed with a saturating add for the same reason each term saturates: the sum of two
    // near-maximum counters must not wrap back through zero on its way to the panel.
    const uint32_t dropped =
        (uint32_t)g_intent_ring.push_dropped + (uint32_t)g_inject_ring.push_dropped - s_ring_dropped_base;
    diag.ring_dropped = (uint16_t)(dropped > UINT16_MAX ? UINT16_MAX : dropped);
    diag.changes_sent = s_intent_probe.changes_sent;
    diag.discarded_link = s_intent_probe.link;
    diag.discarded_suspended = s_intent_probe.suspended;
    diag.discarded_transfer = s_intent_probe.transfer;
    diag.discarded_unanswered = s_intent_probe.unanswered;
    diag.discarded_swallowed = s_intent_probe.swallowed;
    diag.last_rx_id = s_last_rx_id;
    diag.tx_pending = auris_link_tx_pending();
    diag.bracket_open = s_bracket_open ? 1u : 0u;
    diag.resync_phase = (uint8_t)s_resync_phase;

    if (memcmp(&diag, &s_last, sizeof(diag)) == 0)
    {
        return;
    }

    s_last = diag;
    pod_diag_mailbox_publish(&diag);
}
#endif

#ifndef POD_DEV_TOOLS
#define INTENT_PROBE(field) ((void)0) // GESTURE PROBE: nothing in a normal release
#endif

void control_link_poll(pod_state_t *state)
{
    check_service_alive(state);
    check_reconnect_due(state);
    // Before the resync check, so a transfer that just timed out has armed its question.
    bulk_transfer_poll(state);
    check_resync_due(state);

    if (s_confirm_due)
    {
        s_confirm_due = false;
        pod_image_confirm_if_trial();
    }

#ifdef POD_DEV_TOOLS
    note_peak(&s_intent_peak, &g_intent_ring);
#endif
    // Backpressure (docs/pod/03-multicore.md §3.5): each intent becomes at most one frame, so an
    // intent is taken only while the TX queue has a slot for it. A burst then waits in the ring,
    // whose producer refuses new work before a bracket can be cut, instead of the TX queue dropping
    // its newest frames, which stranded a bracket on hardware (2026-10-15). The next IN completion
    // wakes this loop to carry on. A link that cannot deliver discards whatever is popped below, so
    // it keeps draining regardless: holding those intents would only hand them, stale, to the next
    // session.
    pod_intent_event_t intent;
    while ((auris_link_tx_free() > 0 || state->link_state != POD_LINK_ACTIVE || state->bus_suspended ||
            state->transfer_busy) &&
           event_ring_pop(&g_intent_ring, &intent))
    {
        // Before the link-state filter below, which would drop it: it only means anything here.
        if ((pod_intent_kind_t)intent.kind == POD_INTENT_LOADER_READY)
        {
            if (state->link_state == POD_LINK_UPDATING)
            {
                enter_loader();
            }
            continue;
        }

        // The tap fallback (docs/pod/02-usb-transport.md §2.7), only with nothing in flight: a stuck frame is
        // check_reconnect_due's job, and an unread request blocks further taps by itself, so no
        // timer limits the rate.
        if ((pod_intent_kind_t)intent.kind == POD_INTENT_RECONNECT_REQUEST)
        {
            if (state->link_state == POD_LINK_SERVICE_UNAVAILABLE && !state->bus_suspended &&
                auris_link_tx_pending() == 0)
            {
                send_frame(AURIS_MSG_RECONNECT_REQUEST, NULL, 0);
            }
            continue;
        }

        // Always drained, even when there is nobody to send to — leaving intents in the ring
        // would only stall Core 1 behind a full ring and deliver them, stale, to whatever
        // session comes next. Core 1 stops producing once it sees a non-controllable snapshot;
        // this covers the few already in flight when that snapshot was published.
        if (state->link_state != POD_LINK_ACTIVE)
        {
            INTENT_PROBE(link);
            continue;
        }

        // Nothing can reach a suspended host (tud_ready() is false), and a ChangeStart taken here
        // would mark a bracket open that never reached the wire. abandon_gesture already set the
        // swallow rule for a gesture open at the suspend; this covers one that started after it.
        if (state->bus_suspended)
        {
            INTENT_PROBE(suspended);
            continue;
        }

        // A Bulk transfer holds off everything (bulk_transfer.h). Core 1 stops producing once it sees
        // the snapshot; this covers what was already in the ring, and the swallow rule set when the
        // transfer began covers what is left of the gesture afterwards.
        if (state->transfer_busy)
        {
            INTENT_PROBE(transfer);
            continue;
        }

        // A touch in UNANSWERED is only ever a request for the state (docs/pod/02-usb-transport.md §2.8) — it opens no
        // bracket, carries no value, and is the one intent that means anything there.
        if ((pod_intent_kind_t)intent.kind == POD_INTENT_RESYNC_REQUEST)
        {
            if (state->sync_state == POD_SYNC_UNANSWERED)
            {
                send_frame(AURIS_MSG_RESYNC_REQUEST, NULL, 0);
            }
            continue;
        }

        // While the Pod does not know its own values, it must not edit them. Core 1 hides the
        // controls and stops producing brackets on its own, so this covers only what was already
        // in flight when the state changed — but it covers it in the same shape as the swallow
        // rule below, so no delta can appear outside a bracket.
        if (state->sync_state == POD_SYNC_UNANSWERED)
        {
            INTENT_PROBE(unanswered);
            continue;
        }

        // Everything from a bracket Core 0 already closed on the wire (availability lost
        // mid-gesture) is discarded until Core 1 starts a fresh one, so no delta ever appears
        // outside a bracket and no second ChangeEnd is sent.
        if (s_swallow_until_change_start && (pod_intent_kind_t)intent.kind != POD_INTENT_CHANGE_START)
        {
            INTENT_PROBE(swallowed);
            continue;
        }
        s_swallow_until_change_start = false;

        switch ((pod_intent_kind_t)intent.kind)
        {
        case POD_INTENT_CHANGE_START:
            // A new gesture supersedes a resync still being *waited for*: asking now would land
            // the answer mid-bracket, where it would only be filtered out again. The filter
            // above still covers the race where the request went out microseconds earlier.
            //
            // It does not touch an outstanding direct question (WAIT_ANSWER) — see
            // resync_phase_t. That distinction is what stops a user who keeps fiddling from
            // never learning that nothing is landing.
            if (s_resync_phase == RESYNC_PHASE_WAIT_RESYNC)
            {
                resync_disarm();
            }
            s_bracket_open = true;
            s_bracket_kind = (uint8_t)intent.value;
            send_frame(AURIS_MSG_CHANGE_START, NULL, 0);
            INTENT_PROBE(changes_sent);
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
            // Whether this reached the wire decides which wait applies — see resync_arm.
            resync_arm(send_frame(AURIS_MSG_CHANGE_END, NULL, 0));
            // The gesture is over and unconfirmed. The display holds what the user left, and
            // shows nothing about it being pending — on hardware this window is about a
            // millisecond, so an indicator here would flash on every gesture and mean nothing
            // (docs/pod/02-usb-transport.md §2.8, docs/pod/04-display-rendering.md §4.5).
            pod_state_set_sync_state(state, POD_SYNC_PENDING);
            break;

        case POD_INTENT_RESYNC_REQUEST:
        case POD_INTENT_LOADER_READY:
        case POD_INTENT_RECONNECT_REQUEST:
            break; // handled above, before the bracket rules
        }
    }

#ifdef POD_DEV_TOOLS
    // Last, so the snapshot reflects everything this poll did rather than the state it started in.
    publish_diag();
#endif
}
