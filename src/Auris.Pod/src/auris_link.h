// USB transport for Auris Pod's one vendor-class interface (Pod CLAUDE.md §2.1/§2.4).
//
// Owns the four endpoints and nothing above them: it moves bytes, and knows nothing about the
// control-channel message catalog. control_link.c sits on top and owns the protocol.
#pragma once

#include <stdbool.h>
#include <stdint.h>

// Called from within tud_task() on Core 0 for each completed Control-channel (Interrupt OUT)
// transfer. `data`/`len` are the exact bytes of ONE USB transfer — USB preserves that boundary
// end to end, so a frame never spans two calls (see control_link.c's framing note).
typedef void (*auris_link_rx_fn)(const uint8_t *data, uint32_t len, void *ctx);

// Registers the Control-channel receiver. Must be called before tud_init(), and survives bus
// resets — the class driver's own reset only clears transport state, never this.
void auris_link_set_rx_handler(auris_link_rx_fn handler, void *ctx);

// Queues one frame for the Control channel (Interrupt IN). Returns false, without queueing, if
// the link is down or the queue is full; the caller decides whether that matters. Safe to call
// only from Core 0's tud_task() context — the same context the transfer callbacks run in.
bool auris_link_send(const void *frame, uint16_t len);

// Discards everything queued but not yet transmitted. A transfer already in flight is left to
// complete — aborting it mid-flight buys nothing, and one stale frame is cheaper than the
// complication. Used when a new session begins and the backlog is stale by definition.
void auris_link_flush_tx(void);

// How long the frame currently in flight has been waiting for its transfer to complete, in ms;
// 0 when nothing is in flight. When no host read is pending, WinUSB posts no IN token, so a
// frame handed to the endpoint simply never completes — which is the only signal a Pod gets
// that Service was killed without sending ServiceStopping
// (src/Auris.Service/CLAUDE.md §16.5's lazy failure detection). Read from Core 0 only.
uint32_t auris_link_tx_stall_ms(void);

// Frames dropped because the TX queue was full, since boot. Non-zero means the Control channel
// was offered traffic faster than a 1 ms Interrupt endpoint could carry it — worth surfacing
// rather than losing silently (Pod CLAUDE.md §3.5's ring-overflow question, transport side).
uint32_t auris_link_tx_dropped(void);
