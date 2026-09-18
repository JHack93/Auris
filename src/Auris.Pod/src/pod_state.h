// Core-0-owned mirror of "what Service last told/confirmed" (Pod CLAUDE.md §3.2: "the single
// local mirror of Service's last-confirmed state — a read cache ... never an independent
// source of truth", root CLAUDE.md §4.2/§5.1). Touched only from Core 0; Core 1 only ever sees
// snapshots of it pushed over ipc/rings.h's state ring.
#pragma once

#include <stdint.h>

typedef enum
{
    POD_LINK_WAITING_HANDSHAKE = 0,
    POD_LINK_ACTIVE = 1,
    POD_LINK_REJECTED = 2,
} pod_link_state_t;

typedef struct
{
    uint16_t volume; // basis points, 0..10000
    uint8_t muted;    // 0 or 1
    pod_link_state_t link_state;
} pod_state_t;

void pod_state_init(pod_state_t *state);

// Applies a bound (already-clamped) update and pushes a fresh snapshot to Core 1 over the
// state ring, so the interaction simulator's next simulated delta starts from real truth.
void pod_state_set_volume(pod_state_t *state, uint16_t volume);
void pod_state_set_muted(pod_state_t *state, uint8_t muted);
void pod_state_set_link(pod_state_t *state, pod_link_state_t link_state);

// Applies both fields from a StateSync in one publish, rather than two.
void pod_state_apply_sync(pod_state_t *state, uint16_t volume, uint8_t muted);

// Re-publishes the current state to Core 1 without changing it (used right after the initial
// Handshake reply, so Core 1 has a first snapshot to work from).
void pod_state_publish(const pod_state_t *state);
