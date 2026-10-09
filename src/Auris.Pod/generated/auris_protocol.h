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

#define AURIS_PROTOCOL_VERSION 4u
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

#ifdef __cplusplus
}
#endif

#endif // AURIS_PROTOCOL_H
