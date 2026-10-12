#include "ipc/state_mailbox.h"

#include "hardware/sync.h"

// Seqlock: the writer bumps a counter to odd before touching the value and to even after, so a
// reader that sees the same even counter on both sides knows nothing was written in between.
// The writer never blocks — which matters, because it is Core 0's USB path — and the reader
// simply retries, which terminates immediately in practice since publishes are rare relative to
// the retry cost.
static volatile uint32_t s_seq;
static pod_render_state_event_t s_value;

void pod_state_mailbox_publish(const pod_render_state_event_t *value)
{
    s_seq++;
    __dmb(); // odd sequence visible before the value is disturbed
    s_value = *value;
    __dmb(); // value complete before the sequence says so
    s_seq++;
    // Wakes Core 1 when it is parked dark in __wfe() during a bus suspend, so the resume reaches it
    // without its checking on a timer (core1/core1_main.c). Latched, so a publish between its check
    // and its sleep is not lost; otherwise it costs one spurious wake inside a sleep that goes on.
    __sev();
}

void pod_state_mailbox_read(pod_render_state_event_t *out)
{
    for (;;)
    {
        uint32_t before = s_seq;
        if (before & 1u)
        {
            continue; // a publish is in progress
        }

        __dmb();
        *out = s_value;
        __dmb();

        if (s_seq == before)
        {
            return;
        }
    }
}
