#include "ipc/event_ring.h"

#include <stddef.h>

#include "hardware/irq.h"
#include "hardware/structs/sio.h"
#include "hardware/sync.h"
#include "pico/multicore.h"

// All doorbells share one NVIC IRQ per core (DOORBELL_IRQ_NUM(n) == SIO_IRQ_BELL for every n)
// — this project only ever consumes one doorbell per core, so unconditionally clearing every
// pending doorbell bit here is correct and needs no per-instance dispatch.
static void doorbell_isr(void)
{
    sio_hw->doorbell_in_clr = sio_hw->doorbell_in_set;
}

void event_ring_init(event_ring_t *ring, uint8_t *storage, uint16_t slot_size, uint16_t capacity,
                      uint8_t doorbell_num, uint8_t consumer_core_mask)
{
    ring->storage = storage;
    ring->slot_size = slot_size;
    ring->capacity = capacity;
    ring->head = 0;
    ring->tail = 0;
    ring->doorbell_num = doorbell_num;
    ring->consumer_core_mask = consumer_core_mask;
}

void event_ring_arm_consumer(const event_ring_t *ring)
{
    multicore_doorbell_claim(ring->doorbell_num, ring->consumer_core_mask);
    irq_set_exclusive_handler(DOORBELL_IRQ_NUM(ring->doorbell_num), doorbell_isr);
    irq_set_enabled(DOORBELL_IRQ_NUM(ring->doorbell_num), true);
}

bool event_ring_push(event_ring_t *ring, const void *item)
{
    uint16_t next_head = (uint16_t)((ring->head + 1) % ring->capacity);
    if (next_head == ring->tail)
    {
        return false; // full — drop (Pod CLAUDE.md §3.5, overflow policy still open)
    }

    uint8_t *slot = ring->storage + ((size_t)ring->head * ring->slot_size);
    for (uint16_t i = 0; i < ring->slot_size; i++)
    {
        slot[i] = ((const uint8_t *)item)[i];
    }

    __dmb(); // publish the slot contents before publishing the new head
    ring->head = next_head;

    multicore_doorbell_set_other_core(ring->doorbell_num);
    return true;
}

bool event_ring_pop(event_ring_t *ring, void *out_item)
{
    if (event_ring_is_empty(ring))
    {
        return false;
    }

    __dmb(); // pair with the producer's publish barrier before reading the slot
    const uint8_t *slot = ring->storage + ((size_t)ring->tail * ring->slot_size);
    for (uint16_t i = 0; i < ring->slot_size; i++)
    {
        ((uint8_t *)out_item)[i] = slot[i];
    }

    ring->tail = (uint16_t)((ring->tail + 1) % ring->capacity);
    return true;
}
