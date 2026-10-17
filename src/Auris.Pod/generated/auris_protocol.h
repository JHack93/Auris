// ================================================================================================
// GENERATED — DO NOT EDIT. Source: tools/protocol-gen/schema/control_protocol.yaml
// Regenerate with: python tools/protocol-gen/generate.py
// ================================================================================================
#ifndef AURIS_PROTOCOL_H
#define AURIS_PROTOCOL_H

#include <stdint.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

#define AURIS_PROTOCOL_VERSION 7u
#define AURIS_FRAME_HEADER_SIZE 1u
#define AURIS_FRAME_MAX_SIZE 64u
#define AURIS_VOLUME_FULL_SCALE 10000u
#define AURIS_AUDIO_ALIAS_LENGTH 24u
#define AURIS_POD_NAME_LENGTH 24u

typedef enum {
    // Service -> Pod
    AURIS_MSG_HANDSHAKE_REQUEST = 0x01, /* pinned, docs/service/16-pod-protocol.md §16.2 */
    AURIS_MSG_STATE_SYNC = 0x02,
    AURIS_MSG_SET_VOLUME = 0x03,
    AURIS_MSG_SET_MUTE = 0x04,
    AURIS_MSG_HANDSHAKE_REJECTED = 0x05, /* pinned, docs/service/16-pod-protocol.md §16.2 */
    AURIS_MSG_AUDIO_NAME = 0x06,
    AURIS_MSG_SERVICE_STOPPING = 0x07,
    AURIS_MSG_POD_NAME = 0x08,
    AURIS_MSG_ENTER_LOADER = 0x09, /* pinned, docs/service/16-pod-protocol.md §16.2 */

    // Pod -> Service
    AURIS_MSG_HANDSHAKE = 0x81, /* pinned, docs/service/16-pod-protocol.md §16.2 */
    AURIS_MSG_VOLUME_CHANGED = 0x82,
    AURIS_MSG_MUTE_TOGGLED = 0x83,
    AURIS_MSG_CHANGE_START = 0x84,
    AURIS_MSG_CHANGE_END = 0x85,
    AURIS_MSG_RESYNC_REQUEST = 0x86,
    AURIS_MSG_ENTER_LOADER_ACK = 0x87, /* pinned, docs/service/16-pod-protocol.md §16.2 */
    AURIS_MSG_RECONNECT_REQUEST = 0x88,
} auris_control_message_id_t;

// docs/service/06-entity-lifecycle.md §6.5 — paired but the audio endpoint is absent when AudioAvailable is clear.
#define AURIS_STATE_SYNC_FLAGS_PAIRED 0x01u
#define AURIS_STATE_SYNC_FLAGS_AUDIO_AVAILABLE 0x02u

// Audio endpoint direction carried by AudioName. Values mirror Core Audio's EDataFlow.
#define AURIS_AUDIO_NAME_FLOW_RENDER 0x00u
#define AURIS_AUDIO_NAME_FLOW_CAPTURE 0x01u

// The Pod firmware's build (docs/pod/07-toolchain-build.md §7.2). Zero is Release, so a Pod or image that does not say counts as Release.
#define AURIS_POD_BUILD_TYPE_RELEASE 0x00u
#define AURIS_POD_BUILD_TYPE_DEV_RELEASE 0x01u
#define AURIS_POD_BUILD_TYPE_DEBUG 0x02u

#pragma pack(push, 1)

typedef struct {
    uint8_t major;
    uint8_t minor;
    uint8_t patch;
} auris_firmware_version_t;

typedef struct {
    uint8_t _unused; // empty payload; struct kept non-empty for portable sizeof()
} auris_handshake_request_t;

typedef struct {
    uint16_t volume;
    uint8_t muted;
    uint8_t flags; // see AURIS_STATE_SYNC_FLAGS_*
} auris_state_sync_t;

typedef struct {
    uint16_t volume;
} auris_set_volume_t;

typedef struct {
    uint8_t muted;
} auris_set_mute_t;

typedef struct {
    uint16_t expected_protocol_version;
} auris_handshake_rejected_t;

typedef struct {
    uint8_t flow; // see AURIS_AUDIO_NAME_FLOW_*
    uint8_t alias[24];
} auris_audio_name_t;

typedef struct {
    uint8_t _unused; // empty payload; struct kept non-empty for portable sizeof()
} auris_service_stopping_t;

typedef struct {
    uint8_t name[24];
} auris_pod_name_t;

typedef struct {
    uint8_t _unused; // empty payload; struct kept non-empty for portable sizeof()
} auris_enter_loader_t;

typedef struct {
    uint16_t protocol_version;
    auris_firmware_version_t firmware_version;
    uint8_t build_type; // see AURIS_POD_BUILD_TYPE_*
} auris_handshake_t;

typedef struct {
    uint16_t volume;
} auris_volume_changed_t;

typedef struct {
    uint8_t muted;
} auris_mute_toggled_t;

typedef struct {
    uint8_t _unused; // empty payload; struct kept non-empty for portable sizeof()
} auris_change_start_t;

typedef struct {
    uint8_t _unused; // empty payload; struct kept non-empty for portable sizeof()
} auris_change_end_t;

typedef struct {
    uint8_t _unused; // empty payload; struct kept non-empty for portable sizeof()
} auris_resync_request_t;

typedef struct {
    uint8_t _unused; // empty payload; struct kept non-empty for portable sizeof()
} auris_enter_loader_ack_t;

typedef struct {
    uint8_t _unused; // empty payload; struct kept non-empty for portable sizeof()
} auris_reconnect_request_t;

#pragma pack(pop)

_Static_assert(sizeof(auris_state_sync_t) == 4, "auris_state_sync_t size mismatch");
_Static_assert(sizeof(auris_set_volume_t) == 2, "auris_set_volume_t size mismatch");
_Static_assert(sizeof(auris_set_mute_t) == 1, "auris_set_mute_t size mismatch");
_Static_assert(sizeof(auris_handshake_rejected_t) == 2, "auris_handshake_rejected_t size mismatch");
_Static_assert(sizeof(auris_audio_name_t) == 25, "auris_audio_name_t size mismatch");
_Static_assert(sizeof(auris_pod_name_t) == 24, "auris_pod_name_t size mismatch");
_Static_assert(sizeof(auris_handshake_t) == 6, "auris_handshake_t size mismatch");
_Static_assert(sizeof(auris_volume_changed_t) == 2, "auris_volume_changed_t size mismatch");
_Static_assert(sizeof(auris_mute_toggled_t) == 1, "auris_mute_toggled_t size mismatch");

// Empty-payload messages carry a placeholder byte in C (unlike the C# side, where an
// interface-typed struct can be truly zero-sized); AURIS_MSG_*_PAYLOAD_SIZE is always
// the real wire payload size (0 for these), not sizeof() the placeholder struct.
#define AURIS_MSG_HANDSHAKE_REQUEST_PAYLOAD_SIZE 0u
#define AURIS_MSG_STATE_SYNC_PAYLOAD_SIZE 4u
#define AURIS_MSG_SET_VOLUME_PAYLOAD_SIZE 2u
#define AURIS_MSG_SET_MUTE_PAYLOAD_SIZE 1u
#define AURIS_MSG_HANDSHAKE_REJECTED_PAYLOAD_SIZE 2u
#define AURIS_MSG_AUDIO_NAME_PAYLOAD_SIZE 25u
#define AURIS_MSG_SERVICE_STOPPING_PAYLOAD_SIZE 0u
#define AURIS_MSG_POD_NAME_PAYLOAD_SIZE 24u
#define AURIS_MSG_ENTER_LOADER_PAYLOAD_SIZE 0u
#define AURIS_MSG_HANDSHAKE_PAYLOAD_SIZE 6u
#define AURIS_MSG_VOLUME_CHANGED_PAYLOAD_SIZE 2u
#define AURIS_MSG_MUTE_TOGGLED_PAYLOAD_SIZE 1u
#define AURIS_MSG_CHANGE_START_PAYLOAD_SIZE 0u
#define AURIS_MSG_CHANGE_END_PAYLOAD_SIZE 0u
#define AURIS_MSG_RESYNC_REQUEST_PAYLOAD_SIZE 0u
#define AURIS_MSG_ENTER_LOADER_ACK_PAYLOAD_SIZE 0u
#define AURIS_MSG_RECONNECT_REQUEST_PAYLOAD_SIZE 0u

// ------------------------------------------------------------------------------------------------
// Bulk (Data) channel transfers (docs/root/05-interoperability.md §5.3)
// ------------------------------------------------------------------------------------------------

#define AURIS_BULK_PACKET_SIZE 64u
#define AURIS_BULK_HEADER_SIZE 12u
#define AURIS_TUNABLES_SET_MAX_LENGTH 80u
#define AURIS_TUNABLES_ECHO_MAX_LENGTH 164u

// What a Bulk transfer carries. Service→Pod 0x01–0x7F, Pod→Service 0x81–0xFF; a reply is its request | 0x80.
#define AURIS_BULK_KIND_TUNABLES_SET 0x01u
#define AURIS_BULK_KIND_TUNABLES_ECHO 0x81u

// A reply's verdict on the request it answers. Anything but Ok leaves the Pod's values as they were, and the reply still carries them.
#define AURIS_BULK_STATUS_OK 0x00u
#define AURIS_BULK_STATUS_UNSUPPORTED 0x01u
#define AURIS_BULK_STATUS_BAD_LENGTH 0x02u
#define AURIS_BULK_STATUS_BAD_CRC 0x03u
#define AURIS_BULK_STATUS_DUPLICATE_KEY 0x04u
#define AURIS_BULK_STATUS_MALFORMED 0x05u

// A tunable's wire type. Integers only; f32 is not defined until a tunable needs it.
#define AURIS_TUNABLE_TYPE_U8 0x01u
#define AURIS_TUNABLE_TYPE_I8 0x02u
#define AURIS_TUNABLE_TYPE_U16 0x03u
#define AURIS_TUNABLE_TYPE_I16 0x04u
#define AURIS_TUNABLE_TYPE_U32 0x05u
#define AURIS_TUNABLE_TYPE_I32 0x06u

// Why the Pod skipped one TunablesSet entry. The rest of the set is still adopted.
#define AURIS_TUNABLE_REJECT_REASON_UNKNOWN_KEY 0x01u
#define AURIS_TUNABLE_REJECT_REASON_WRONG_TYPE 0x02u

// The value's size on the wire, or 0 for a type this contract does not define.
#define AURIS_TUNABLE_TYPE_SIZE(t) (((t) == AURIS_TUNABLE_TYPE_U8) ? 1u : ((t) == AURIS_TUNABLE_TYPE_I8) ? 1u : ((t) == AURIS_TUNABLE_TYPE_U16) ? 2u : ((t) == AURIS_TUNABLE_TYPE_I16) ? 2u : ((t) == AURIS_TUNABLE_TYPE_U32) ? 4u : ((t) == AURIS_TUNABLE_TYPE_I32) ? 4u : 0u)

#pragma pack(push, 1)
typedef struct {
    uint8_t kind; // see AURIS_BULK_KIND_*
    uint8_t status; // see AURIS_BULK_STATUS_*
    uint16_t seq;
    uint32_t length;
    uint32_t crc32;
} auris_bulk_header_t;
#pragma pack(pop)
_Static_assert(sizeof(auris_bulk_header_t) == 12, "auris_bulk_header_t size mismatch");

// ------------------------------------------------------------------------------------------------
// Pod tunables (docs/pod/09-runtime-tunables.md §9): the firmware clamps to these ranges and starts on these
// defaults. Each tunable's reasoning is beside it in the schema.
// ------------------------------------------------------------------------------------------------

#define AURIS_TUNABLE_COUNT 16u

// How long the Pod waits for Service's resync when its own ChangeEnd never reached the host.
#define AURIS_TUNABLE_RESYNC_TIMEOUT_MS_KEY 0x0001u
#define AURIS_TUNABLE_RESYNC_TIMEOUT_MS_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_RESYNC_TIMEOUT_MS_DEFAULT 2000u
#define AURIS_TUNABLE_RESYNC_TIMEOUT_MS_MIN 200u
#define AURIS_TUNABLE_RESYNC_TIMEOUT_MS_MAX 10000u

// How long a frame may sit in flight before the Pod concludes nobody is reading it.
#define AURIS_TUNABLE_SERVICE_STALL_TIMEOUT_MS_KEY 0x0002u
#define AURIS_TUNABLE_SERVICE_STALL_TIMEOUT_MS_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_SERVICE_STALL_TIMEOUT_MS_DEFAULT 1000u
#define AURIS_TUNABLE_SERVICE_STALL_TIMEOUT_MS_MIN 200u
#define AURIS_TUNABLE_SERVICE_STALL_TIMEOUT_MS_MAX 10000u

// How long the Pod waits for something it has reason to expect immediately, after the prompting frame was delivered.
#define AURIS_TUNABLE_RESYNC_GRACE_MS_KEY 0x0003u
#define AURIS_TUNABLE_RESYNC_GRACE_MS_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_RESYNC_GRACE_MS_DEFAULT 400u
#define AURIS_TUNABLE_RESYNC_GRACE_MS_MIN 200u
#define AURIS_TUNABLE_RESYNC_GRACE_MS_MAX 10000u

// How long the Pod waits for the next packet of a transfer before dropping it.
#define AURIS_TUNABLE_BULK_RECEIVE_TIMEOUT_MS_KEY 0x0004u
#define AURIS_TUNABLE_BULK_RECEIVE_TIMEOUT_MS_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_BULK_RECEIVE_TIMEOUT_MS_DEFAULT 500u
#define AURIS_TUNABLE_BULK_RECEIVE_TIMEOUT_MS_MIN 100u
#define AURIS_TUNABLE_BULK_RECEIVE_TIMEOUT_MS_MAX 10000u

// How long a reply packet may wait for the host to read it before the Pod drops the reply.
#define AURIS_TUNABLE_BULK_SEND_TIMEOUT_MS_KEY 0x0005u
#define AURIS_TUNABLE_BULK_SEND_TIMEOUT_MS_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_BULK_SEND_TIMEOUT_MS_DEFAULT 500u
#define AURIS_TUNABLE_BULK_SEND_TIMEOUT_MS_MIN 100u
#define AURIS_TUNABLE_BULK_SEND_TIMEOUT_MS_MAX 10000u

// Core 1's loop period; keep it well under read_period_ms.
#define AURIS_TUNABLE_TICK_MS_KEY 0x0101u
#define AURIS_TUNABLE_TICK_MS_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_TICK_MS_DEFAULT 2u
#define AURIS_TUNABLE_TICK_MS_MIN 1u
#define AURIS_TUNABLE_TICK_MS_MAX 20u

// How often LVGL takes what the touch driver has queued.
#define AURIS_TUNABLE_READ_PERIOD_MS_KEY 0x0102u
#define AURIS_TUNABLE_READ_PERIOD_MS_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_READ_PERIOD_MS_DEFAULT 5u
#define AURIS_TUNABLE_READ_PERIOD_MS_MIN 1u
#define AURIS_TUNABLE_READ_PERIOD_MS_MAX 50u

// How far a finger may travel before a press on the mute area stops being a tap.
#define AURIS_TUNABLE_MOVE_CANCEL_PX_KEY 0x0103u
#define AURIS_TUNABLE_MOVE_CANCEL_PX_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_MOVE_CANCEL_PX_DEFAULT 40u
#define AURIS_TUNABLE_MOVE_CANCEL_PX_MIN 8u
#define AURIS_TUNABLE_MOVE_CANCEL_PX_MAX 200u

// How far past either end of the arc's sweep a press still counts as aiming at that end.
#define AURIS_TUNABLE_ARC_GAP_TOLERANCE_DEG_KEY 0x0104u
#define AURIS_TUNABLE_ARC_GAP_TOLERANCE_DEG_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_ARC_GAP_TOLERANCE_DEG_DEFAULT 12u
#define AURIS_TUNABLE_ARC_GAP_TOLERANCE_DEG_MIN 0u
#define AURIS_TUNABLE_ARC_GAP_TOLERANCE_DEG_MAX 44u

// The arc's slew rate, in degrees per second.
#define AURIS_TUNABLE_ARC_CHANGE_RATE_KEY 0x0105u
#define AURIS_TUNABLE_ARC_CHANGE_RATE_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_ARC_CHANGE_RATE_DEFAULT 3600u
#define AURIS_TUNABLE_ARC_CHANGE_RATE_MIN 90u
#define AURIS_TUNABLE_ARC_CHANGE_RATE_MAX 20000u

// How long a contact may go without a fresh interrupt before the controller is asked directly.
#define AURIS_TUNABLE_CONTACT_CONFIRM_MS_KEY 0x0106u
#define AURIS_TUNABLE_CONTACT_CONFIRM_MS_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_CONTACT_CONFIRM_MS_DEFAULT 100u
#define AURIS_TUNABLE_CONTACT_CONFIRM_MS_MIN 20u
#define AURIS_TUNABLE_CONTACT_CONFIRM_MS_MAX 2000u

// How far along its travel a panel must be dragged, in percent, for a release to finish the movement.
#define AURIS_TUNABLE_SLIDE_COMMIT_PCT_KEY 0x0107u
#define AURIS_TUNABLE_SLIDE_COMMIT_PCT_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_SLIDE_COMMIT_PCT_DEFAULT 25u
#define AURIS_TUNABLE_SLIDE_COMMIT_PCT_MIN 5u
#define AURIS_TUNABLE_SLIDE_COMMIT_PCT_MAX 95u

// A release faster than this, in px/s, finishes or undoes the movement however far it was dragged.
#define AURIS_TUNABLE_SLIDE_FLING_PX_S_KEY 0x0108u
#define AURIS_TUNABLE_SLIDE_FLING_PX_S_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_SLIDE_FLING_PX_S_DEFAULT 300u
#define AURIS_TUNABLE_SLIDE_FLING_PX_S_MIN 100u
#define AURIS_TUNABLE_SLIDE_FLING_PX_S_MAX 5000u

// How fast a released panel travels the rest of the way, in px/s.
#define AURIS_TUNABLE_SLIDE_SETTLE_PX_S_KEY 0x0109u
#define AURIS_TUNABLE_SLIDE_SETTLE_PX_S_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_SLIDE_SETTLE_PX_S_DEFAULT 2000u
#define AURIS_TUNABLE_SLIDE_SETTLE_PX_S_MIN 300u
#define AURIS_TUNABLE_SLIDE_SETTLE_PX_S_MAX 10000u

// A list released faster than this, in px/s, carries on scrolling.
#define AURIS_TUNABLE_SCROLL_FLING_MIN_PX_S_KEY 0x010Au
#define AURIS_TUNABLE_SCROLL_FLING_MIN_PX_S_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_SCROLL_FLING_MIN_PX_S_DEFAULT 300u
#define AURIS_TUNABLE_SCROLL_FLING_MIN_PX_S_MIN 50u
#define AURIS_TUNABLE_SCROLL_FLING_MIN_PX_S_MAX 5000u

// How fast a scrolling list slows down, in px/s².
#define AURIS_TUNABLE_SCROLL_DECEL_PX_S2_KEY 0x010Bu
#define AURIS_TUNABLE_SCROLL_DECEL_PX_S2_TYPE AURIS_TUNABLE_TYPE_U16
#define AURIS_TUNABLE_SCROLL_DECEL_PX_S2_DEFAULT 1500u
#define AURIS_TUNABLE_SCROLL_DECEL_PX_S2_MIN 500u
#define AURIS_TUNABLE_SCROLL_DECEL_PX_S2_MAX 20000u

// Every tunable, in catalog order, for building tables: X(field, group, key, type, default, min, max)
#define AURIS_TUNABLES(X) \
    X(resync_timeout_ms, link, AURIS_TUNABLE_RESYNC_TIMEOUT_MS_KEY, AURIS_TUNABLE_RESYNC_TIMEOUT_MS_TYPE, AURIS_TUNABLE_RESYNC_TIMEOUT_MS_DEFAULT, AURIS_TUNABLE_RESYNC_TIMEOUT_MS_MIN, AURIS_TUNABLE_RESYNC_TIMEOUT_MS_MAX) \
    X(service_stall_timeout_ms, link, AURIS_TUNABLE_SERVICE_STALL_TIMEOUT_MS_KEY, AURIS_TUNABLE_SERVICE_STALL_TIMEOUT_MS_TYPE, AURIS_TUNABLE_SERVICE_STALL_TIMEOUT_MS_DEFAULT, AURIS_TUNABLE_SERVICE_STALL_TIMEOUT_MS_MIN, AURIS_TUNABLE_SERVICE_STALL_TIMEOUT_MS_MAX) \
    X(resync_grace_ms, link, AURIS_TUNABLE_RESYNC_GRACE_MS_KEY, AURIS_TUNABLE_RESYNC_GRACE_MS_TYPE, AURIS_TUNABLE_RESYNC_GRACE_MS_DEFAULT, AURIS_TUNABLE_RESYNC_GRACE_MS_MIN, AURIS_TUNABLE_RESYNC_GRACE_MS_MAX) \
    X(bulk_receive_timeout_ms, link, AURIS_TUNABLE_BULK_RECEIVE_TIMEOUT_MS_KEY, AURIS_TUNABLE_BULK_RECEIVE_TIMEOUT_MS_TYPE, AURIS_TUNABLE_BULK_RECEIVE_TIMEOUT_MS_DEFAULT, AURIS_TUNABLE_BULK_RECEIVE_TIMEOUT_MS_MIN, AURIS_TUNABLE_BULK_RECEIVE_TIMEOUT_MS_MAX) \
    X(bulk_send_timeout_ms, link, AURIS_TUNABLE_BULK_SEND_TIMEOUT_MS_KEY, AURIS_TUNABLE_BULK_SEND_TIMEOUT_MS_TYPE, AURIS_TUNABLE_BULK_SEND_TIMEOUT_MS_DEFAULT, AURIS_TUNABLE_BULK_SEND_TIMEOUT_MS_MIN, AURIS_TUNABLE_BULK_SEND_TIMEOUT_MS_MAX) \
    X(tick_ms, input, AURIS_TUNABLE_TICK_MS_KEY, AURIS_TUNABLE_TICK_MS_TYPE, AURIS_TUNABLE_TICK_MS_DEFAULT, AURIS_TUNABLE_TICK_MS_MIN, AURIS_TUNABLE_TICK_MS_MAX) \
    X(read_period_ms, input, AURIS_TUNABLE_READ_PERIOD_MS_KEY, AURIS_TUNABLE_READ_PERIOD_MS_TYPE, AURIS_TUNABLE_READ_PERIOD_MS_DEFAULT, AURIS_TUNABLE_READ_PERIOD_MS_MIN, AURIS_TUNABLE_READ_PERIOD_MS_MAX) \
    X(move_cancel_px, input, AURIS_TUNABLE_MOVE_CANCEL_PX_KEY, AURIS_TUNABLE_MOVE_CANCEL_PX_TYPE, AURIS_TUNABLE_MOVE_CANCEL_PX_DEFAULT, AURIS_TUNABLE_MOVE_CANCEL_PX_MIN, AURIS_TUNABLE_MOVE_CANCEL_PX_MAX) \
    X(arc_gap_tolerance_deg, input, AURIS_TUNABLE_ARC_GAP_TOLERANCE_DEG_KEY, AURIS_TUNABLE_ARC_GAP_TOLERANCE_DEG_TYPE, AURIS_TUNABLE_ARC_GAP_TOLERANCE_DEG_DEFAULT, AURIS_TUNABLE_ARC_GAP_TOLERANCE_DEG_MIN, AURIS_TUNABLE_ARC_GAP_TOLERANCE_DEG_MAX) \
    X(arc_change_rate, input, AURIS_TUNABLE_ARC_CHANGE_RATE_KEY, AURIS_TUNABLE_ARC_CHANGE_RATE_TYPE, AURIS_TUNABLE_ARC_CHANGE_RATE_DEFAULT, AURIS_TUNABLE_ARC_CHANGE_RATE_MIN, AURIS_TUNABLE_ARC_CHANGE_RATE_MAX) \
    X(contact_confirm_ms, input, AURIS_TUNABLE_CONTACT_CONFIRM_MS_KEY, AURIS_TUNABLE_CONTACT_CONFIRM_MS_TYPE, AURIS_TUNABLE_CONTACT_CONFIRM_MS_DEFAULT, AURIS_TUNABLE_CONTACT_CONFIRM_MS_MIN, AURIS_TUNABLE_CONTACT_CONFIRM_MS_MAX) \
    X(slide_commit_pct, input, AURIS_TUNABLE_SLIDE_COMMIT_PCT_KEY, AURIS_TUNABLE_SLIDE_COMMIT_PCT_TYPE, AURIS_TUNABLE_SLIDE_COMMIT_PCT_DEFAULT, AURIS_TUNABLE_SLIDE_COMMIT_PCT_MIN, AURIS_TUNABLE_SLIDE_COMMIT_PCT_MAX) \
    X(slide_fling_px_s, input, AURIS_TUNABLE_SLIDE_FLING_PX_S_KEY, AURIS_TUNABLE_SLIDE_FLING_PX_S_TYPE, AURIS_TUNABLE_SLIDE_FLING_PX_S_DEFAULT, AURIS_TUNABLE_SLIDE_FLING_PX_S_MIN, AURIS_TUNABLE_SLIDE_FLING_PX_S_MAX) \
    X(slide_settle_px_s, input, AURIS_TUNABLE_SLIDE_SETTLE_PX_S_KEY, AURIS_TUNABLE_SLIDE_SETTLE_PX_S_TYPE, AURIS_TUNABLE_SLIDE_SETTLE_PX_S_DEFAULT, AURIS_TUNABLE_SLIDE_SETTLE_PX_S_MIN, AURIS_TUNABLE_SLIDE_SETTLE_PX_S_MAX) \
    X(scroll_fling_min_px_s, input, AURIS_TUNABLE_SCROLL_FLING_MIN_PX_S_KEY, AURIS_TUNABLE_SCROLL_FLING_MIN_PX_S_TYPE, AURIS_TUNABLE_SCROLL_FLING_MIN_PX_S_DEFAULT, AURIS_TUNABLE_SCROLL_FLING_MIN_PX_S_MIN, AURIS_TUNABLE_SCROLL_FLING_MIN_PX_S_MAX) \
    X(scroll_decel_px_s2, input, AURIS_TUNABLE_SCROLL_DECEL_PX_S2_KEY, AURIS_TUNABLE_SCROLL_DECEL_PX_S2_TYPE, AURIS_TUNABLE_SCROLL_DECEL_PX_S2_DEFAULT, AURIS_TUNABLE_SCROLL_DECEL_PX_S2_MIN, AURIS_TUNABLE_SCROLL_DECEL_PX_S2_MAX)

#ifdef __cplusplus
}
#endif

#endif // AURIS_PROTOCOL_H
