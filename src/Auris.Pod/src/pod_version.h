// Auris Pod firmware version — one definition, two consumers:
//   - the `Handshake` message's FirmwareVersion field (Major.Minor.Patch, src/Auris.Service/CLAUDE.md §16.2)
//   - the USB device descriptor's bcdDevice
//
// Tying bcdDevice to the firmware version is deliberate. Windows caches its driver-search verdict
// per (VID, PID, bcdDevice) (Pod CLAUDE.md §2.4), so a version that moves with the firmware means
// a descriptor change can never silently inherit an older build's verdict. It is a convenience,
// not a substitute for clearing the cache deliberately when bring-up goes wrong.
#pragma once

#include <stdint.h>

#define AURIS_POD_FIRMWARE_MAJOR 0
#define AURIS_POD_FIRMWARE_MINOR 3
#define AURIS_POD_FIRMWARE_PATCH 0

// BCD: Major in the high byte, Minor in the low byte. 0.1 -> 0x0001 (verified in the linked
// binary, not just intended), 0.2 -> 0x0002, 0.3 -> 0x0003.
#define AURIS_POD_BCD_DEVICE                                                                       \
    ((uint16_t)(((AURIS_POD_FIRMWARE_MAJOR / 10) << 12) | ((AURIS_POD_FIRMWARE_MAJOR % 10) << 8) | \
                ((AURIS_POD_FIRMWARE_MINOR / 10) << 4) | (AURIS_POD_FIRMWARE_MINOR % 10)))
