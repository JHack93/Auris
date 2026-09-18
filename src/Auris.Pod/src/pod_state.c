#include "pod_state.h"

#include "ipc/events.h"
#include "ipc/rings.h"

void pod_state_init(pod_state_t *state)
{
    state->volume = 0;
    state->muted = 0;
    state->link_state = POD_LINK_WAITING_HANDSHAKE;
}

void pod_state_publish(const pod_state_t *state)
{
    pod_render_state_event_t event = {
        .volume = state->volume,
        .muted = state->muted,
        .link_active = (uint8_t)(state->link_state == POD_LINK_ACTIVE ? 1 : 0),
    };
    // Best-effort: a full ring means Core 1 hasn't drained the last snapshot yet, and the next
    // change will publish a fresher one anyway (Pod CLAUDE.md §3.5, overflow policy still open).
    (void)event_ring_push(&g_state_ring, &event);
}

void pod_state_set_volume(pod_state_t *state, uint16_t volume)
{
    state->volume = volume;
    pod_state_publish(state);
}

void pod_state_set_muted(pod_state_t *state, uint8_t muted)
{
    state->muted = muted;
    pod_state_publish(state);
}

void pod_state_set_link(pod_state_t *state, pod_link_state_t link_state)
{
    state->link_state = link_state;
    pod_state_publish(state);
}

void pod_state_apply_sync(pod_state_t *state, uint16_t volume, uint8_t muted)
{
    state->volume = volume;
    state->muted = muted;
    pod_state_publish(state);
}
