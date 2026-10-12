// Bulk (Data) channel transfers (docs/root/05-interoperability.md §5.3, docs/pod/02-usb-transport.md
// §2.3). Core 0 only, inside tud_task() and control_link_poll().
//
// A transfer is a header (auris_bulk_header_t) and `length` payload bytes from Service, answered by
// one reply from the Pod with the same `seq`. Today one kind is understood: TunablesSet, answered by
// TunablesEcho (tunable_set.h). From its header until its reply has been read by the host, the Pod
// holds off normal operation — any gesture is dropped and the controls give way to a spinner
// (pod_state.h's transfer_busy) — and Service ignores the control channel.
//
// Every wait is an idle timeout, restarted on each packet, so none depends on the transfer's length:
//
//   receiving  bulk_receive_timeout_ms for the next packet of the stream
//   replying   bulk_send_timeout_ms for the host to read the next packet of the reply
//   after      resync_grace_ms, once the reply is delivered, for Service's StateSync (control_link.c)
//
// Any of them expiring drops the transfer and the Pod asks for a StateSync, exactly as after a
// gesture whose answer never came. What was received is ignored, and the values stay as they were.
//
// A kind the Pod does not know, and a TunablesSet too long to hold, are refused at the header —
// Unsupported or BadLength — with no waiting state: the payload that follows is read and discarded,
// then the refusal goes out.
#pragma once

#include "pod_state.h"

// Before tud_init(), like control_link_init.
void bulk_transfer_init(pod_state_t *state);

// The timeouts, and dropping a transfer whose session or bus went away. From control_link_poll.
void bulk_transfer_poll(pod_state_t *state);

// Drops whatever transfer is in progress, without asking for anything: the session it belonged to is
// over (a HandshakeRequest).
void bulk_transfer_abort(void);
