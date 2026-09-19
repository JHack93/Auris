// Core 0 -> Core 1 diagnostics snapshot, for the on-Pod debug screen.
//
// Same single-slot seqlock as ipc/state_mailbox.h, for the same reason and then one more: only
// the newest counters have any value, so there is no queue to fall behind on and no overflow
// policy to get wrong. The extra reason is that the writer is Core 0's USB path, which must never
// block on the render core — least of all to publish telemetry.
#pragma once

#include "ipc/events.h"

// Core 0 only.
void pod_diag_mailbox_publish(const pod_diag_event_t *value);

// Core 1 only. Always a consistent snapshot, never a mix of two publishes. Before the first
// publish it reads back zeroed, which shows as "nothing received yet" — the correct thing to
// display when Core 0 has not spoken.
void pod_diag_mailbox_read(pod_diag_event_t *out);
