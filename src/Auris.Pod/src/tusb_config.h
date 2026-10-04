// TinyUSB device stack configuration for Auris Pod.
//
// CFG_TUSB_MCU / CFG_TUSB_OS are injected automatically by pico-sdk's tinyusb.cmake when
// linking the `tinyusb_device` target (confirmed: lib/tinyusb/hw/bsp/rp2040/family.cmake) —
// not defined here. Vendor-class only: no CDC/HID/MSC/MIDI (root CLAUDE.md §4.3, docs/root/05-interoperability.md §5.3,
// docs/pod/02-usb-transport.md §2 — no manual driver install means no standard USB class either).

#ifndef _TUSB_CONFIG_H_
#define _TUSB_CONFIG_H_

#ifdef __cplusplus
extern "C" {
#endif

#ifndef BOARD_TUD_RHPORT
#define BOARD_TUD_RHPORT 0
#endif

#ifndef BOARD_TUD_MAX_SPEED
// RP2350's on-chip USB PHY is Full Speed only (docs/pod/02-usb-transport.md §2.3) — not a choice to make here.
#define BOARD_TUD_MAX_SPEED OPT_MODE_FULL_SPEED
#endif

#ifndef CFG_TUSB_OS
#define CFG_TUSB_OS OPT_OS_NONE
#endif

#ifndef CFG_TUSB_DEBUG
#define CFG_TUSB_DEBUG 0
#endif

#define CFG_TUD_ENABLED 1
#define CFG_TUD_MAX_SPEED BOARD_TUD_MAX_SPEED

#ifndef CFG_TUSB_MEM_SECTION
#define CFG_TUSB_MEM_SECTION
#endif

#ifndef CFG_TUSB_MEM_ALIGN
#define CFG_TUSB_MEM_ALIGN __attribute__((aligned(4)))
#endif

#ifndef CFG_TUD_ENDPOINT0_SIZE
#define CFG_TUD_ENDPOINT0_SIZE 64
#endif

//------------- CLASS -------------//
#define CFG_TUD_CDC 0
#define CFG_TUD_MSC 0
#define CFG_TUD_HID 0
#define CFG_TUD_MIDI 0
// Stock vendor class DISABLED — Pod supplies its own class driver (src/auris_link.c). The stock
// one keeps a single tx/rx stream per instance, so on a four-endpoint interface each additional
// IN endpoint overwrites the previous one's stream and only the last pair stays reachable
// (docs/pod/02-usb-transport.md §2.4). The MS OS 2.0 descriptor is still served with it compiled out: usbd.c
// routes every vendor control request to tud_vendor_control_xfer_cb at device level.
#define CFG_TUD_VENDOR 0

#ifdef __cplusplus
}
#endif

#endif /* _TUSB_CONFIG_H_ */
