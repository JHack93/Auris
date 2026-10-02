// Spike: reboot into the boot ROM's USB loader from firmware, with the mass-storage drive disabled,
// so only the PICOBOOT interface enumerates. See README.md for what this proves.
//
// Deliberately nothing else: no USB stack, no panel, no flash access. Three seconds after power-up
// it hands over to the boot ROM. A real Pod would do this on a command from Service instead.
#include "pico/bootrom.h"
#include "pico/stdlib.h"

// rom_reset_usb_boot's disable_interface_mask: bit 0 is the mass-storage drive, bit 1 PICOBOOT.
#define DISABLE_MSD 0x01u

int main(void)
{
    sleep_ms(3000);
    rom_reset_usb_boot(0, DISABLE_MSD);
}
