#include "tunables.h"

#include "auris_protocol.h"

// Starts on the contract's defaults, so the values are right before tunable_set_init() runs.
static pod_tunables_t s_tunables = {
    .resync_timeout_ms = AURIS_TUNABLE_RESYNC_TIMEOUT_MS_DEFAULT,
    .service_stall_timeout_ms = AURIS_TUNABLE_SERVICE_STALL_TIMEOUT_MS_DEFAULT,
    .resync_grace_ms = AURIS_TUNABLE_RESYNC_GRACE_MS_DEFAULT,
    .bulk_receive_timeout_ms = AURIS_TUNABLE_BULK_RECEIVE_TIMEOUT_MS_DEFAULT,
    .bulk_send_timeout_ms = AURIS_TUNABLE_BULK_SEND_TIMEOUT_MS_DEFAULT,
};

const pod_tunables_t *pod_tunables(void)
{
    return &s_tunables;
}

void pod_tunables_adopt(const pod_tunables_t *values)
{
    s_tunables = *values;
}
