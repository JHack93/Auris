#include "pod_state.h"

#include <string.h>

#include "auris_protocol.h"
#include "ipc/events.h"
#include "ipc/state_mailbox.h"

// What the Pod shows before Service has named the endpoint. Reached only in the window between a
// session starting and its first AudioName, which Service closes before it sets Paired (docs/service/16-pod-protocol.md §16.4) —
// and while `audio_identity_known` is 0 the consumer is free to ignore it entirely.
static void clear_audio_identity(pod_state_t *state)
{
    state->audio_flow = AURIS_AUDIO_NAME_FLOW_CAPTURE;
    state->audio_identity_known = 0;
    state->audio_alias[0] = '\0';
}

void pod_state_init(pod_state_t *state)
{
    clear_audio_identity(state);
    state->pod_name[0] = '\0';
    state->volume = 0;
    state->muted = 0;
    state->link_state = POD_LINK_WAITING_HANDSHAKE;
    state->flags = 0;
    state->flags_known = 0;
    state->sync_state = POD_SYNC_CONFIRMED;
    state->bus_suspended = 0;
    state->transfer_busy = 0;
    state->pc_outdated = 0;
    // Starts at 1, not 0, so the very first publish already differs from the zeroed mailbox a
    // consumer reads before Core 0 has ever spoken — otherwise the first real snapshot would look
    // like "nothing new" and never be adopted.
    state->confirm_seq = 1;
    // These two start at 0, matching the consumer's zeroed copies: before any mid-bracket sync
    // there is nothing for them to say.
    state->volume_seq = 0;
    state->muted_seq = 0;
}

uint8_t pod_state_is_controllable(const pod_state_t *state)
{
    if (state->link_state != POD_LINK_ACTIVE || !state->flags_known || state->bus_suspended ||
        state->transfer_busy)
    {
        return 0;
    }

    const uint8_t required = AURIS_STATE_SYNC_FLAGS_PAIRED | AURIS_STATE_SYNC_FLAGS_AUDIO_AVAILABLE;
    return (uint8_t)((state->flags & required) == required ? 1 : 0);
}

void pod_state_publish(const pod_state_t *state)
{
    pod_render_state_event_t event = {
        .volume = state->volume,
        .muted = state->muted,
        .link_state = (uint8_t)state->link_state,
        .flags = state->flags,
        .flags_known = state->flags_known,
        .controllable = pod_state_is_controllable(state),
        .bus_suspended = state->bus_suspended,
        .transfer_busy = state->transfer_busy,
        .pc_outdated = state->pc_outdated,
        .sync_state = (uint8_t)state->sync_state,
        .confirm_seq = state->confirm_seq,
        .volume_seq = state->volume_seq,
        .muted_seq = state->muted_seq,
        .audio_flow = state->audio_flow,
        .audio_identity_known = state->audio_identity_known,
    };
    memcpy(event.audio_alias, state->audio_alias, sizeof(event.audio_alias));
    memcpy(event.pod_name, state->pod_name, sizeof(event.pod_name));
    // Latest wins, unconditionally — no queue, so no burst of StateSync messages can leave a
    // stale value behind (ipc/state_mailbox.h).
    pod_state_mailbox_publish(&event);
}

// The session boundary itself, without the publish, so a caller with more to set publishes once.
static void enter_link(pod_state_t *state, pod_link_state_t link_state)
{
    state->link_state = link_state;

    // Every call here is a session boundary — including ACTIVE -> ACTIVE, which is a *new*
    // Service introducing itself mid-session (docs/service/16-pod-protocol.md §16.2). That case used
    // to be exempted, which left the Pod carrying the dead session's pairing into the new one and
    // emitting intent to a Service that had told it nothing yet — exactly what docs/service/06-entity-lifecycle.md §6.5 forbids.
    // Hardware-confirmed 2026-09-19.
    //
    // Whatever Service last said about pairing belonged to the session that just ended.
    state->flags = 0;
    state->flags_known = 0;
    // Same reasoning for trust: a question left unanswered by a session that is over must not
    // make the next one start out distrusted. The new session's first StateSync is what sets
    // this properly, and nothing is emitted before it arrives anyway.
    state->sync_state = POD_SYNC_CONFIRMED;
    // And the same for the identity: the endpoint named by the previous session is not this
    // session's endpoint until this session says so. Carrying it across would let a Pod re-paired
    // to a speaker keep drawing a microphone until the new Service happened to mention it — the
    // pairing bug above, in a field the user can actually read.
    clear_audio_identity(state);
    // The name too: it is what the previous Service had saved, and this one sends its own before
    // anything else (docs/service/16-pod-protocol.md §16.7). Until it does, the screen shows the default rather than a stale name.
    state->pod_name[0] = '\0';
    // A transfer belongs to the session it started in; bulk_transfer.c drops it on the same events.
    state->transfer_busy = 0;
    // Set again by pod_state_set_rejected, the one boundary that has a verdict to carry.
    state->pc_outdated = 0;
}

void pod_state_set_link(pod_state_t *state, pod_link_state_t link_state)
{
    enter_link(state, link_state);
    pod_state_publish(state);
}

void pod_state_set_rejected(pod_state_t *state, uint16_t expected_protocol_version)
{
    enter_link(state, POD_LINK_REJECTED);
    state->pc_outdated = expected_protocol_version < AURIS_PROTOCOL_VERSION ? 1u : 0u;
    pod_state_publish(state);
}

void pod_state_apply_pod_name(pod_state_t *state, const uint8_t *name)
{
    memcpy(state->pod_name, name, AURIS_POD_NAME_LENGTH);
    state->pod_name[AURIS_POD_NAME_LENGTH] = '\0'; // same reason as the alias below
    pod_state_publish(state);
}

void pod_state_apply_audio_name(pod_state_t *state, uint8_t flow, const uint8_t *alias)
{
    state->audio_flow = flow;
    memcpy(state->audio_alias, alias, AURIS_AUDIO_ALIAS_LENGTH);
    // The wire pads with NULs but does not guarantee one: a 24-byte alias fills the field exactly.
    state->audio_alias[AURIS_AUDIO_ALIAS_LENGTH] = '\0';
    state->audio_identity_known = 1;
    pod_state_publish(state);
}

void pod_state_apply_sync_flags_only(pod_state_t *state, uint8_t flags)
{
    state->flags = flags;
    state->flags_known = 1;
    pod_state_publish(state);
}

void pod_state_apply_sync_volume_only(pod_state_t *state, uint16_t volume, uint8_t flags)
{
    state->volume = volume;
    state->volume_seq++;
    pod_state_apply_sync_flags_only(state, flags); // publishes
}

void pod_state_apply_sync_muted_only(pod_state_t *state, uint8_t muted, uint8_t flags)
{
    state->muted = muted;
    state->muted_seq++;
    pod_state_apply_sync_flags_only(state, flags); // publishes
}

void pod_state_apply_sync(pod_state_t *state, uint16_t volume, uint8_t muted, uint8_t flags)
{
    state->volume = volume;
    state->muted = muted;
    state->flags = flags;
    state->flags_known = 1;
    // Service has spoken, so whatever the Pod was holding provisionally is superseded and its
    // trust is restored — this is the *only* way out of UNANSWERED (docs/pod/02-usb-transport.md §2.8).
    state->sync_state = POD_SYNC_CONFIRMED;
    state->confirm_seq++;
    pod_state_publish(state);
}

void pod_state_set_bus_suspended(pod_state_t *state, uint8_t suspended)
{
    suspended = suspended ? 1u : 0u;
    if (state->bus_suspended == suspended)
    {
        return;
    }
    state->bus_suspended = suspended;
    pod_state_publish(state);
}

void pod_state_set_transfer_busy(pod_state_t *state, uint8_t busy)
{
    busy = busy ? 1u : 0u;
    if (state->transfer_busy == busy)
    {
        return;
    }
    state->transfer_busy = busy;
    pod_state_publish(state);
}

void pod_state_set_sync_state(pod_state_t *state, pod_sync_state_t sync_state)
{
    if (state->sync_state == sync_state)
    {
        return;
    }
    state->sync_state = sync_state;
    pod_state_publish(state);
}
