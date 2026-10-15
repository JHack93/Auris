// USB transport for Auris Pod's one vendor-class interface (docs/pod/02-usb-transport.md §2.1/§2.4).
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

// The Data channel (Bulk, docs/pod/02-usb-transport.md §2.3), one packet at a time each way, for
// bulk_transfer.c. `rx` gets each received packet, exactly as one USB transfer delivered it;
// `tx_done` runs when the packet handed to auris_link_data_send has been read by the host. Both run
// inside tud_task() on Core 0. Set before tud_init(), like the Control-channel receiver.
typedef void (*auris_link_tx_done_fn)(void *ctx);
void auris_link_set_data_handlers(auris_link_rx_fn rx, auris_link_tx_done_fn tx_done, void *ctx);

// Hands one packet (at most 64 bytes) to the Bulk IN endpoint. False, without sending, if the link
// is down or a packet is still waiting for the host. There is no abort: a packet the host never
// reads stays in flight until it does, or until a bus reset. Core 0 only.
bool auris_link_data_send(const void *packet, uint16_t len);
bool auris_link_data_tx_busy(void);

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
// (docs/service/16-pod-protocol.md §16.5's lazy failure detection). Read from Core 0 only.
uint32_t auris_link_tx_stall_ms(void);

// Restarts the stall clock without touching the queue. For a bus resume: a frame in flight when
// the host suspended the bus could not complete while it slept, and that time says nothing about
// whether Service is still there — charged to the stall clock, a PC sleep would read as a dead
// Service the instant it woke (docs/pod/02-usb-transport.md §2.7). Read from Core 0 only.
void auris_link_restart_stall_clock(void);

// Frames queued but not yet handed over to the host: everything still waiting plus the one in
// flight. Zero means everything sent so far has completed, which on this transport means the
// host took the bytes — a host with no read pending gets no IN token, so a transfer to it never
// completes at all (see the stall clock above).
//
// This is what lets timing be keyed on *delivery* rather than on a worst case (docs/pod/02-usb-transport.md §2.8): once a
// ChangeEnd has been delivered, Service has it, its own change-timeout-ms is irrelevant, and a
// resync is due immediately rather than eventually. Read from Core 0 only.
uint8_t auris_link_tx_pending(void);

// Slots the TX queue can still take. Core 0 takes an intent from the ring only while one is free,
// so a burst waits in the ring rather than being dropped here (docs/pod/03-multicore.md §3.5).
// Read from Core 0 only.
uint8_t auris_link_tx_free(void);

#ifdef POD_DEV_TOOLS
// Dev builds only, for the dev-tools page (docs/pod/04-display-rendering.md §4.9).
//
// Frames dropped because the TX queue was full, since boot. Non-zero means the Control channel
// was offered traffic faster than a 1 ms Interrupt endpoint could carry it — worth surfacing
// rather than losing silently (docs/pod/03-multicore.md §3.5's ring-overflow question, transport side).
uint32_t auris_link_tx_dropped(void);

// The same count, but only for the current session — zeroed by
// auris_link_tx_dropped_begin_session() when a HandshakeRequest opens one.
//
// Both numbers exist because they answer different questions and the campaign needed both on the
// panel at once. Per-session says "is THIS session healthy", which the since-boot figure cannot,
// since a fresh session inherits a dead one's total. Since-boot preserves the evidence, which a
// session-scoped counter alone would destroy at exactly the wrong moment: the drops worth seeing
// happen while the host is dying, and they are only ever read after reconnecting — a reset on
// Handshake would have shown 0 and hidden the 135 that produced Phase 5's frame-budget finding.
uint32_t auris_link_tx_dropped_session(void);
void auris_link_tx_dropped_begin_session(void);

// Both counts back to zero: the dev-tools page's Reset. While its recording is stopped neither counts.
void auris_link_tx_dropped_reset(void);
#endif
