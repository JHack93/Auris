// Generic fixed-size SPSC ring buffer over shared SRAM, paired with a hardware doorbell
// (pico_multicore, RP2350-only) as the consumer's wake signal — docs/pod/03-multicore.md §3.3.
//
// One producer core, one consumer core, fixed at construction. `volatile` head/tail plus
// `__dmb()` barriers, no spinlock: correct for exactly one writer and one reader.
#pragma once

#include <stdbool.h>
#include <stdint.h>

typedef struct
{
    uint8_t *storage;         // capacity * slot_size bytes
    uint16_t slot_size;
    uint16_t capacity;        // number of slots
    volatile uint16_t head;   // next slot the producer will write
    volatile uint16_t tail;   // next slot the consumer will read
    uint8_t doorbell_num;     // rung by the producer after a push, to wake the consumer core
    uint8_t consumer_core_mask; // 0b01 = core 0, 0b10 = core 1 (multicore_doorbell_* convention)

#ifdef POD_DEV_TOOLS
    // Pushes refused because the ring was full — the event is GONE. Producer-owned, so it needs no
    // barrier and cannot tear against the consumer. Counted only on the full-ring path, which is
    // itself the fault being diagnosed, so a working ring pays nothing for it. The high-water mark
    // is not here: Core 0 takes it for both rings (control_link.c), so Core 1's push stays bare.
    uint16_t push_dropped;
#endif
} event_ring_t;

void event_ring_init(event_ring_t *ring, uint8_t *storage, uint16_t slot_size, uint16_t capacity,
                      uint8_t doorbell_num, uint8_t consumer_core_mask);

// Called once, from the *consuming* core (NVIC is per-core on RP2350 — this must run on the
// core that should receive the wake), after event_ring_init: claims the doorbell and installs
// the IRQ that wakes this core's __wfe() sleep.
void event_ring_arm_consumer(const event_ring_t *ring);

// Producer side only. Returns false if the ring is full: the newest event is dropped. Producers
// that must not lose a particular event check event_ring_free first (docs/pod/03-multicore.md §3.5).
bool event_ring_push(event_ring_t *ring, const void *item);

// Consumer side only. Returns false if the ring is empty.
bool event_ring_pop(event_ring_t *ring, void *out_item);

static inline bool event_ring_is_empty(const event_ring_t *ring)
{
    return ring->head == ring->tail;
}

// Slots currently occupied. Safe to call from either core, but only ever approximately true when
// called from the core that does not own the index that moved — which is fine, because its only
// caller is the dev-tools telemetry (ipc/events.h's pod_diag_event_t). Both indices are
// single-word volatile reads, so the answer is always a real occupancy the ring held recently,
// never a torn value.
//
// Usable capacity is one less than the slot count: the ring distinguishes full from empty by
// leaving one slot unused (see event_ring_push).
static inline uint16_t event_ring_used(const event_ring_t *ring)
{
    const uint16_t head = ring->head;
    const uint16_t tail = ring->tail;
    return (uint16_t)((head >= tail) ? (head - tail) : (ring->capacity - tail + head));
}

// Slots a push can still fill. Exact when called by the producer, which owns `head`; `tail` only
// moves forward under it, so the true room can only be larger than reported, never smaller — a
// producer that sees room for n pushes is guaranteed n successful pushes.
static inline uint16_t event_ring_free(const event_ring_t *ring)
{
    return (uint16_t)(ring->capacity - 1u - event_ring_used(ring));
}
