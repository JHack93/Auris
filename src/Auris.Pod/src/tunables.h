// Runtime tunables — every value in the firmware that is a *choice* rather than a fact.
//
// These are deliberately runtime state behind accessors, not #defines, even though nothing sets
// them over the wire yet. The point is that turning one into a real settable value later is a
// matter of adding a message and calling a setter, with no hunt through the code for a constant
// baked into a comparison, and no second place where the same number is spelled again.
//
// Two distinct ownerships, which must not be blurred (docs/pod/09-runtime-tunables.md §9):
//
//   SERVICE-OWNED - protocol timing that only makes sense paired with Service's own settings.
//     These are meaningless for a user to set on the device, because they are one half of a
//     relationship with a value that lives on the PC.
//
//   POD-OWNED - things about this piece of hardware that have no counterpart on the PC at all
//     (brightness, idle dimming, and whatever else the UI grows). These belong on the Pod,
//     settable from the Pod, and eventually persisted there.
//
// NOT tunable, and deliberately absent from this file: the watchdog window and its nudge period
// (watchdog.c). Those are a safety mechanism, not a preference — a bad value does not degrade
// behaviour, it stops the Pod recovering from a wedged core. Nothing external should be able to
// reach them.
#pragma once

#include <stdint.h>

typedef struct
{
    // SERVICE-OWNED. The LONG wait, used only when the Pod's own ChangeEnd never reached the
    // host — today, when the TX queue dropped it (docs/pod/02-usb-transport.md §2.4). Then and only then is Service still
    // waiting on its own sliding timeout before it will say anything, so the Pod must wait it
    // out. A delivered ChangeEnd uses resync_grace_ms below instead (docs/pod/02-usb-transport.md §2.8).
    //
    // This must sit a notch above Service's change-timeout-ms
    // (docs/service/03-macro-architecture.md §3.8.1): a lost ChangeEnd means Service only lifts echo suppression on that sliding
    // timeout, so a Pod that asks sooner interrupts a Service that is correctly still quiet.
    //
    // That relationship is deliberately NOT computed here. The Pod does not hold a copy of
    // change-timeout-ms and never should — a copy of a value owned elsewhere, which nothing on
    // the wire currently carries, is a number guaranteed to be a guess and silently wrong the
    // moment the real one is tuned. The two are meant to be set together as one paired setting
    // on the side that knows both, which computes the margin and sends the Pod the result. What
    // arrives here is simply a number, and the default below is only what to do until one does.
    uint16_t resync_timeout_ms;

    // SERVICE-OWNED. How long a frame may sit in flight before the Pod concludes nobody is
    // reading it (docs/pod/02-usb-transport.md §2.7, docs/service/16-pod-protocol.md §16.5).
    uint16_t service_stall_timeout_ms;

    // SERVICE-OWNED. How long the Pod waits for something it has reason to expect *immediately*,
    // measured from the moment the frame that prompts it has actually been delivered (docs/pod/02-usb-transport.md §2.8):
    // Service's resync after a delivered ChangeEnd, and the answer to a delivered ResyncRequest.
    //
    // Both were observed at ~1 ms on hardware, so this is a patience budget against host-side
    // scheduling, not a latency estimate — which is why it is in the hundreds of milliseconds
    // while resync_timeout_ms above is in thousands. The long wait applies only where Service
    // genuinely has nothing to answer yet; this one applies everywhere else.
    //
    // No ordering constraint against service_stall_timeout_ms is needed, because this clock does
    // not start until the frame has been delivered. An undelivered frame is the stall detector's
    // business by construction, so "alive but not answering" and "gone" can no longer be confused
    // by the choice of two numbers.
    uint16_t resync_grace_ms;
} pod_tunables_t;

void pod_tunables_init(void);

const pod_tunables_t *pod_tunables(void);

// Setters clamp rather than reject: these will eventually be fed by messages from off-device,
// and a value that is out of range should degrade to something workable rather than leave the
// Pod unable to detect a dead host or asking Service for a resync every few milliseconds.
// Return the value actually adopted, so a caller can report what happened.
uint16_t pod_tunables_set_resync_timeout_ms(uint16_t value);
uint16_t pod_tunables_set_service_stall_timeout_ms(uint16_t value);
uint16_t pod_tunables_set_resync_grace_ms(uint16_t value);
