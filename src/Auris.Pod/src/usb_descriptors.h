// Endpoint layout and vendor-request identity, shared between the descriptor bytes
// (usb_descriptors.c) and the class driver that opens them (auris_link.c).
//
// ONE non-composite vendor-class interface carrying FOUR endpoints (docs/pod/02-usb-transport.md §2.1/§2.3).
#pragma once

#include <stdint.h>

// The single interface. There is no second one: a second interface would make the device
// composite, which Pod deliberately is not (docs/pod/02-usb-transport.md §2.1).
enum
{
    ITF_NUM_LINK = 0,
    ITF_NUM_TOTAL,
};

// Control channel (Interrupt) — realtime protocol traffic, the only channel with logic in v1.
#define EPNUM_CONTROL_OUT 0x01
#define EPNUM_CONTROL_IN 0x81

// Data channel (Bulk) — enumerated and WinUSB-bound now, inert in v1 (docs/pod/02-usb-transport.md §2.3).
#define EPNUM_DATA_OUT 0x02
#define EPNUM_DATA_IN 0x82

// Full-Speed maximum for both Interrupt and Bulk. The RP2350's on-chip PHY is Full Speed only,
// so this is a hardware ceiling, not a preference (docs/pod/02-usb-transport.md §2.3).
#define EP_SIZE 64

#define CONTROL_EP_INTERVAL_MS 1
#define DATA_EP_INTERVAL 0 // ignored for Bulk

// Vendor request code, advertised in the BOS MS OS 2.0 platform capability and matched in
// tud_vendor_control_xfer_cb() to serve the descriptor set (docs/pod/02-usb-transport.md §2.2).
enum
{
    VENDOR_REQUEST_MICROSOFT = 1,
};

extern uint8_t const desc_ms_os_20[];
