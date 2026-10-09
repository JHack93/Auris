// Endpoint layout and vendor-request identity, shared between the descriptor bytes
// (usb_descriptors.c) and the class driver that opens them (auris_link.c).
//
// ONE non-composite vendor-class interface carrying FOUR endpoints (docs/pod/02-usb-transport.md §2.1/§2.3).
#pragma once

#include <stdint.h>

// The Pod's USB identity: the device descriptor's VID/PID, and the same pair declared as binary
// info so Auris Service can tell an Auris image in flash through the boot ROM's loader
// (docs/pod/10-firmware-update.md §10.8). Both come from here so they cannot drift.
// DO NOT CHANGE: Windows' driver binding and every Pod in the field depend on them.
#define AURIS_USB_VID 0x1209 // pid.codes shared VID
#define AURIS_USB_PID 0x4155 // chosen freely under it; see PodIdentity.cs for the full note

// The binary-info entry carrying that pair as one value, VID in the high half, under Auris's own
// tag. Mirrored in Auris.Contracts (PicobinImage); like a protocol ID, it never changes.
#define AURIS_BI_TAG BINARY_INFO_MAKE_TAG('A', 'U')
#define AURIS_BI_ID_USB_ID 0x5f0b2c71

// The build type (AURIS_POD_BUILD_TYPE_*, POD_BUILD_TYPE_ID from CMakeLists.txt) as binary info, so
// the PC can tell a Dev-Release image from a Release one in a file or in flash
// (docs/pod/10-firmware-update.md §10.8). Same tag, same never-changes rule.
#define AURIS_BI_ID_BUILD_TYPE 0x3c7e91a4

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
