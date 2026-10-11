// Core 0 -> Core 1 diagnostics snapshot for the dev-tools page, and the page's two requests back.
// Dev builds only (POD_DEV_TOOLS): a normal release has no page to read it, so none of it is built.
//
// The snapshot is the same single-slot seqlock as ipc/state_mailbox.h, for the same reason and then
// one more: only the newest counters have any value, so there is no queue to fall behind on and no
// overflow policy to get wrong. The extra reason is that the writer is Core 0's USB path, which must
// never block on the render core — least of all to publish telemetry.
//
// Recording is everything counted over time for the page: on Core 0 the inbound frames, lost frames,
// the rings' high-water marks, the snapshot itself, the temperature history (temp_monitor.h) and the
// USB bus events (usb_bus_probe.h); on Core 1 the touch counters (touch/ft6146.h). It runs from boot,
// whether or not the page is open, so peaks are caught during normal use; the page's Stop pauses all
// of it and Reset clears all of it (docs/pod/04-display-rendering.md §4.9).
#pragma once

#include <stdbool.h>

#include "ipc/events.h"

// Core 0 only.
void pod_diag_mailbox_publish(const pod_diag_event_t *value);

// Core 1 only. Always a consistent snapshot, never a mix of two publishes. Before the first
// publish it reads back zeroed, which shows as "nothing received yet" — the correct thing to
// display when Core 0 has not spoken.
void pod_diag_mailbox_read(pod_diag_event_t *out);

// Written by Core 1 (the page's Start/Stop), read by Core 0 on every poll. On at boot, and RAM only:
// a reboot always records again.
void pod_diag_set_recording(bool on);
bool pod_diag_recording(void);

// Core 1: asks Core 0 to clear what it records, and wakes it so the next snapshot already shows it
// cleared. Core 0 takes the request with pod_diag_take_reset_request.
void pod_diag_request_reset(void);

// Core 0: true once for each request made since the last call.
bool pod_diag_take_reset_request(void);
