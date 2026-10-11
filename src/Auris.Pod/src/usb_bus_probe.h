// What the USB bus does to the Pod, counted: mount, unmount, suspend and resume. Dev builds only
// (POD_DEV_TOOLS), shown on the Info page.
//
// A record, not behaviour: control_link.c owns TinyUSB's bus callbacks and acts on them (docs/pod/02-usb-transport.md §2.7), and
// reports each one here. It is what established, on hardware 2026-10-01, that disabling the device
// in Device Manager suspends the bus and re-enabling it mounts it again, while a PC sleep suspends
// and resumes it with no new mount.
//
// Written on Core 0 only, from tud_task(); read on Core 1. Each field is one aligned 32-bit word
// with a single writer, so a read is never torn; the fields are not read as one consistent set,
// which a counter shown once a second does not need.
#pragma once

#ifdef POD_DEV_TOOLS

#include <stdint.h>

typedef enum
{
    USB_BUS_EVENT_NONE = 0,
    USB_BUS_EVENT_MOUNT,
    USB_BUS_EVENT_UNMOUNT,
    USB_BUS_EVENT_SUSPEND,
    USB_BUS_EVENT_RESUME,
} usb_bus_event_t;

typedef struct
{
    uint32_t mounts;
    uint32_t unmounts;
    uint32_t suspends;
    uint32_t resumes;
    usb_bus_event_t last;
    uint32_t last_ms; // ms since boot of the last event; meaningless while last is NONE
} usb_bus_probe_t;

void usb_bus_probe_record(usb_bus_event_t event); // counts nothing while the dev-tools page has recording stopped
void usb_bus_probe_reset(void);                   // Core 0, for the page's Reset
void usb_bus_probe_read(usb_bus_probe_t *out);

#endif
