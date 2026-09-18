#include "ipc/rings.h"

#include "ipc/events.h"

static uint8_t s_state_storage[POD_RING_CAPACITY * sizeof(pod_render_state_event_t)];
static uint8_t s_intent_storage[POD_RING_CAPACITY * sizeof(pod_intent_event_t)];

event_ring_t g_state_ring;
event_ring_t g_intent_ring;

void pod_rings_init(void)
{
    event_ring_init(&g_state_ring, s_state_storage, sizeof(pod_render_state_event_t), POD_RING_CAPACITY,
                     /* doorbell */ 0, /* consumer = core 1 */ 0b10);
    event_ring_init(&g_intent_ring, s_intent_storage, sizeof(pod_intent_event_t), POD_RING_CAPACITY,
                     /* doorbell */ 1, /* consumer = core 0 */ 0b01);
}
