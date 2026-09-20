# Auris Pod firmware. Toolchain confirmed working end-to-end (Pod CLAUDE.md Â§7):
# pico-sdk 2.3.1, picotool 2.3.1, ARM GNU Toolchain 15.2.1 (xPack), all under D:\.
# Board: WaveShare RP2350 Touch AMOLED 1.43". Declared as pico2 until 2026-09-20, copying the
# vendor's own top-level CMakeLists.txt - which is wrong about the flash size, harmlessly for
# their demos and not harmlessly for ours. See boards/waveshare_rp2350_touch_amoled_143.h.

set(PICO_BOARD_HEADER_DIRS ${CMAKE_CURRENT_LIST_DIR}/boards)
set(PICO_BOARD waveshare_rp2350_touch_amoled_143 CACHE STRING "Board type")

# Falls back to the confirmed dev-machine install if PICO_SDK_PATH isn't set in the
# environment (Pod CLAUDE.md Â§7); an explicit env var or -DPICO_SDK_PATH= still wins.
if (NOT DEFINED ENV{PICO_SDK_PATH} AND NOT DEFINED PICO_SDK_PATH)
    set(PICO_SDK_PATH "<ProgramFiles>/RaspberryPi/pico-sdk")
endif ()

cmake_minimum_required(VERSION 3.13)

include(pico_sdk_import.cmake)

project(auris_pod C CXX ASM)

set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 17)

if (PICO_SDK_VERSION_STRING VERSION_LESS "2.1.0")
    message(FATAL_ERROR "Raspberry Pi Pico SDK version 2.1.0 (or later) required. Your version is ${PICO_SDK_VERSION_STRING}")
endif ()

pico_sdk_init()

if (NOT TARGET tinyusb_device)
    message(FATAL_ERROR "TinyUSB device support not available for this pico-sdk build â€” Auris Pod needs it (root CLAUDE.md Â§2/Â§5.3).")
endif ()

add_executable(auris_pod
    src/main.c
    src/usb_descriptors.c
    src/auris_link.c
    src/control_link.c
    src/pod_state.c
    src/watchdog.c
    src/tunables.c
    src/pod_settings.c
    src/storage/flash_raw.c
    src/storage/settings_store.c
    src/storage/flash_stress.c
    src/ipc/event_ring.c
    src/ipc/rings.c
    src/ipc/state_mailbox.c
    src/ipc/diag_mailbox.c
    src/core1/core1_main.c
    src/display/qspi_pio.c
    src/display/co5300.c
    src/ui/font6x7.c
    src/ui/text_panel.c
    src/ui/debug_screen.c
)

# The panel's QSPI bus is a PIO program, not a hardware peripheral (Pod CLAUDE.md Â§4.1). The
# assembled header lands in the build tree, which is why that is on the include path below.
pico_generate_pio_header(auris_pod ${CMAKE_CURRENT_LIST_DIR}/src/display/qspi_pio.pio)

target_include_directories(auris_pod PRIVATE
    src
    generated
    ${CMAKE_CURRENT_BINARY_DIR}
)

# No stdio over USB (pico_enable_stdio_usb) â€” the real descriptor set is vendor-class
# only (Pod CLAUDE.md Â§2), no CDC interface exists to carry it (Â§6.6). No UART wired
# up yet either (Â§7). On-device observability is the debug SCREEN (src/ui/debug_screen.h),
# which is deliberately not a USB channel: a channel over USB goes dark in the one case
# that most needs watching, the host being gone. The WinUSB test bench
# (tests/Auris.PodTestBench) remains the host-side half.
pico_enable_stdio_usb(auris_pod 0)
pico_enable_stdio_uart(auris_pod 0)

target_link_libraries(auris_pod PRIVATE
    pico_stdlib
    pico_multicore
    pico_unique_id
    tinyusb_device
    hardware_pio
    hardware_dma
    hardware_flash
    # Brings flash_safe_execute, which owns the cross-core lockout a flash write needs. Doing that
    # by hand was the piece of this most likely to be got subtly wrong (src/storage/flash_raw.c).
    pico_flash
)

# TEMPORARY build option (src/storage/flash_stress.h): a maximum-stress sweep of the whole
# writable flash region, to exercise a storage layer whose write path had never executed. OFF by
# default - a normal build contains none of it. Configure with -DPOD_FLASH_STRESS=ON to enable.
# Delete this option, the source file and its call sites once it has answered its question, the
# way POD_LOAD_TEST was deleted before it.
# TEMPORARY build option: replaces row 8 (BRK/RSY) with the settings actually loaded from flash
# at boot. Writes nothing - it exists purely to read back what a previous build left behind, which
# is the only way to prove a record survives a power cycle and a firmware update (§9.1). Goes away
# with POD_FLASH_STRESS.
option(POD_SETTINGS_READOUT "Show the loaded settings on the debug screen instead of BRK/RSY" OFF)
if (POD_SETTINGS_READOUT)
    target_compile_definitions(auris_pod PRIVATE POD_SETTINGS_READOUT=1)
endif ()

option(POD_FLASH_STRESS "Build the temporary flash stress sweep (see src/storage/flash_stress.h)" OFF)
if (POD_FLASH_STRESS)
    target_compile_definitions(auris_pod PRIVATE POD_FLASH_STRESS=1)
    message(WARNING "POD_FLASH_STRESS is ON - this build erases and rewrites the ENTIRE reserved "
                    "flash region on every boot, including the settings slots. Not for normal use.")
endif ()

pico_add_extra_outputs(auris_pod)

# Keeps src/storage/flash_layout.h honest - see cmake/check_image_bounds.cmake for why the
# linker cannot do this for us. POD_FLASH_IMAGE_LIMIT must match the value in that header.
add_custom_command(TARGET auris_pod POST_BUILD
    COMMAND ${CMAKE_COMMAND}
        -DIMAGE=$<TARGET_FILE_DIR:auris_pod>/auris_pod.bin
        -DLIMIT=4194304
        -P ${CMAKE_CURRENT_LIST_DIR}/cmake/check_image_bounds.cmake
    VERBATIM)

