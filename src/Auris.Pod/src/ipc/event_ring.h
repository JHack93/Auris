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

    // Producer-owned telemetry: written only by the pushing core, so they need no barrier of their
    // own and cannot tear against the consumer.
    //
    // Peak exists because instantaneous occupancy cannot answer docs/pod/03-multicore.md §3.5's question. The debug screen
    // samples `event_ring_used` on its tick; a ring that fills to 12 and drains between two ticks
    // reads 0 on both, which is exactly what Phase 5 saw at load. A high-water mark is the only
    // reading that distinguishes "never came close" from "repeatedly nearly full".
    uint16_t peak_used;
    uint16_t push_dropped;    // pushes refused because the ring was full — the event is GONE
} event_ring_t;

void event_ring_init(event_ring_t *ring, uint8_t *storage, uint16_t slot_size, uint16_t capacity,
                      uint8_t doorbell_num, uint8_t consumer_core_mask);

// Called once, from the *consuming* core (NVIC is per-core on RP2350 — this must run on the
// core that should receive the wake), after event_ring_init: claims the doorbell and installs
// the IRQ that wakes this core's __wfe() sleep.
void event_ring_arm_consumer(const event_ring_t *ring);

// Producer side only. Returns false if the ring is full (event dropped — docs/pod/03-multicore.md §3.5,
// overflow policy still open; dropping the newest event is the simplest safe default until a
// real policy is chosen).
bool event_ring_push(event_ring_t *ring, const void *item);

// Consumer side only. Returns false if the ring is empty.
bool event_ring_pop(event_ring_t *ring, void *out_item);

static inline bool event_ring_is_empty(const event_ring_t *ring)
{
    return ring->head == ring->tail;
}

// Slots currently occupied. Safe to call from either core, but only ever approximately true when
// called from the core that does not own the index that moved — which is fine, because its only
// caller is the debug screen's telemetry (ipc/events.h's pod_diag_event_t). Both indices are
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
