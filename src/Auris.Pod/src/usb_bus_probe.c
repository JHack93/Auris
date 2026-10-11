#include "usb_bus_probe.h"

#ifdef POD_DEV_TOOLS

#include "hardware/sync.h"
#include "pico/time.h"

#include "ipc/diag_mailbox.h"

static volatile uint32_t s_counts[5]; // indexed by usb_bus_event_t; [NONE] unused
static volatile uint32_t s_last;
static volatile uint32_t s_last_ms;

void usb_bus_probe_record(usb_bus_event_t event)
{
    if (!pod_diag_recording())
    {
        return;
    }
    s_counts[event]++;
    // Time first, so a reader that sees the new kind never pairs it with the previous event's time.
    s_last_ms = to_ms_since_boot(get_absolute_time());
    __dmb();
    s_last = (uint32_t)event;
}

void usb_bus_probe_reset(void)
{
    s_last = (uint32_t)USB_BUS_EVENT_NONE;
    __dmb();
    for (unsigned i = 0; i < sizeof(s_counts) / sizeof(s_counts[0]); i++)
    {
        s_counts[i] = 0;
    }
}

void usb_bus_probe_read(usb_bus_probe_t *out)
{
    out->mounts = s_counts[USB_BUS_EVENT_MOUNT];
    out->unmounts = s_counts[USB_BUS_EVENT_UNMOUNT];
    out->suspends = s_counts[USB_BUS_EVENT_SUSPEND];
    out->resumes = s_counts[USB_BUS_EVENT_RESUME];
    out->last = (usb_bus_event_t)s_last;
    __dmb();
    out->last_ms = s_last_ms;
}

#endif
