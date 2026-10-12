// Link tunables — protocol timing whose meaning is relative to something on the PC
// (docs/pod/09-runtime-tunables.md §9). Core 0 only.
//
// Their defaults and ranges are the contract's (tools/protocol-gen/schema/control_protocol.yaml,
// `tunables:`, group `link`), where the reasoning behind each number also lives. A Pod normally runs
// on those defaults for life; a Dev-Release PC may push an override for the session, which
// tunable_set.c clamps and adopts here (docs/pod/09-runtime-tunables.md §9.1: never persisted).
//
// The Pod holds no copy of any Service setting: what arrives here is simply a number. In particular
// resync_timeout_ms is not computed against Service's change-timeout-ms — keeping the two sensible
// is manual calibration (docs/service/18-release-variants.md §18.2).
//
// NOT tunable, and deliberately absent: the watchdog window and its nudge period (watchdog.c).
// Those are a safety mechanism, not a preference — a bad value does not degrade behaviour, it stops
// the Pod recovering from a wedged core. Nothing external should be able to reach them.
#pragma once

#include <stdint.h>

typedef struct
{
    // The LONG wait, used only when the Pod's own ChangeEnd never reached the host — today, when
    // the TX queue dropped it (docs/pod/02-usb-transport.md §2.4). Then and only then is Service
    // still waiting on its own sliding timeout before it will say anything, so the Pod must wait it
    // out. A delivered ChangeEnd uses resync_grace_ms instead (docs/pod/02-usb-transport.md §2.8).
    uint16_t resync_timeout_ms;

    // How long a frame may sit in flight before the Pod concludes nobody is reading it
    // (docs/pod/02-usb-transport.md §2.7, docs/service/16-pod-protocol.md §16.5).
    uint16_t service_stall_timeout_ms;

    // How long the Pod waits for something it has reason to expect *immediately*, measured from the
    // moment the frame that prompts it has actually been delivered (docs/pod/02-usb-transport.md
    // §2.8): Service's resync after a delivered ChangeEnd or a delivered tunables echo, and the
    // answer to a delivered ResyncRequest. No ordering constraint against service_stall_timeout_ms
    // is needed, because this clock does not start until the frame has been delivered.
    uint16_t resync_grace_ms;

    // A Bulk transfer's idle timeouts (bulk_transfer.c): the next packet of a stream, and the host
    // reading the next packet of a reply. Reset on every packet, so independent of length.
    uint16_t bulk_receive_timeout_ms;
    uint16_t bulk_send_timeout_ms;
} pod_tunables_t;

const pod_tunables_t *pod_tunables(void);

// Replaces every value at once, already clamped. Only tunable_set.c calls this.
void pod_tunables_adopt(const pod_tunables_t *values);
