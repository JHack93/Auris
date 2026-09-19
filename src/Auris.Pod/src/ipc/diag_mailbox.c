#include "ipc/diag_mailbox.h"

#include "hardware/sync.h"

// Identical seqlock to ipc/state_mailbox.c — see that file for why the writer never blocks and
// why the reader's retry terminates immediately in practice.
static volatile uint32_t s_seq;
static pod_diag_event_t s_value;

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
