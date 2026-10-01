// Auris Pod firmware version, reported in the `Handshake` message's FirmwareVersion field
// (Major.Minor.Patch, src/Auris.Service/CLAUDE.md §16.2).
//
// It deliberately does not feed the USB descriptor's bcdDevice, which is a fixed hardware revision
// (usb_descriptors.c, Pod CLAUDE.md §2.4).
#pragma once

#define AURIS_POD_FIRMWARE_MAJOR 0
#define AURIS_POD_FIRMWARE_MINOR 5
#define AURIS_POD_FIRMWARE_PATCH 0
