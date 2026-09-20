// Board header for the WaveShare RP2350 Touch AMOLED 1.43".
//
// This board is NOT a Pico 2. It shares the MCU and little else, and the one difference that
// matters here is the QSPI flash part: the schematic in "WaveShare RP2350 Touch AMOLED
// datasheet.pdf" shows a W25Q128JVSI - 128 Mbit, 16 MB - where a Pico 2 carries 4 MB. The
// device's own silkscreen and the vendor's published specification agree.
//
// Until 2026-09-20 both this project and WaveShare's own demo declared PICO_BOARD=pico2, whose
// SDK header hardcodes 4 MB. Nothing in the vendor demos comes within two orders of magnitude of
// that bound, so the wrong constant never surfaced, and we inherited the line verbatim.
//
// It surfaces the moment anything persists. A reserved region derived from PICO_FLASH_SIZE_BYTES
// would sit at the 4 MB mark - real, addressable flash, so nothing would appear broken - and
// would MOVE if the constant were later corrected. Every deployed Pod's settings would then read
// as absent and silently fall back to defaults: a factory reset delivered by a firmware update,
// with no crash to point at it. Hence this header, and hence storage/flash_layout.h pinning the
// regions to absolute addresses rather than deriving them from anything the SDK may revise.
//
// PICO_FLASH_SIZE_BYTES is #ifndef-guarded in pico2.h, so defining it first and then including
// the stock header is the whole mechanism - no SDK fork, no patch.
#ifndef _BOARDS_WAVESHARE_RP2350_TOUCH_AMOLED_143_H
#define _BOARDS_WAVESHARE_RP2350_TOUCH_AMOLED_143_H

// pico_cmake_set_default PICO_FLASH_SIZE_BYTES = (16 * 1024 * 1024)
#define PICO_FLASH_SIZE_BYTES (16 * 1024 * 1024)

#include "boards/pico2.h"

#endif
