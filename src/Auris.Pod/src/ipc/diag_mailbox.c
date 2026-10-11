#include "ipc/diag_mailbox.h"

#ifdef POD_DEV_TOOLS

#include <stdint.h>

#include "hardware/sync.h"

// Identical seqlock to ipc/state_mailbox.c — see that file for why the writer never blocks and
// why the reader's retry terminates immediately in practice.
static volatile uint32_t s_seq;
static pod_diag_event_t s_value;

// One writer each, so no lock: the flag is Core 1's alone, and the reset request is a counter Core 1
// only increments and Core 0 only compares with the last value it saw. A plain flag set by one core
// and cleared by the other could lose a request made between Core 0's read and its clear.
static volatile bool s_recording = true;
static volatile uint32_t s_reset_requests;
static uint32_t s_reset_seen; // Core 0's

void pod_diag_mailbox_publish(const pod_diag_event_t *value)
{
    s_seq++;
    __dmb();
    s_value = *value;
    __dmb();
    s_seq++;
}

void pod_diag_mailbox_read(pod_diag_event_t *out)
{
    for (;;)
    {
        uint32_t before = s_seq;
        if (before & 1u)
        {
            continue;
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

void pod_diag_set_recording(bool on)
{
    s_recording = on;
    __sev(); // so Core 0 publishes the current figures now rather than at its next wake
}

bool pod_diag_recording(void)
{
    return s_recording;
}

void pod_diag_request_reset(void)
{
    s_reset_requests++;
    __dmb();
    __sev();
}

bool pod_diag_take_reset_request(void)
{
    const uint32_t now = s_reset_requests;
    if (now == s_reset_seen)
    {
        return false;
    }
    s_reset_seen = now;
    return true;
}

#endif
