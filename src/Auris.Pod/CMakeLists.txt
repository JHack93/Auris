# Auris Pod firmware. Toolchain confirmed working end-to-end (Pod CLAUDE.md Â§7):
# pico-sdk 2.3.1, picotool 2.3.1, ARM GNU Toolchain 15.2.1 (xPack), all under D:\.
# Board: WaveShare RP2350 Touch AMOLED 1.43" â€” a plain "pico2" board (RP2350, Arm
# Cortex-M33), confirmed against the vendor's own top-level CMakeLists.txt.

set(PICO_BOARD pico2 CACHE STRING "Board type")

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
    src/ipc/event_ring.c
    src/ipc/rings.c
    src/ipc/state_mailbox.c
    src/ipc/diag_mailbox.c
    src/core1/interaction_sim.c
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

# Phase 5 of the duplex campaign (docs/clipboard/pod-duplex-test-plan.md): swaps the interaction
# simulator's pacing for back-to-back gestures that can outrun the 16-entry rings and the 16-slot
# TX queue. Off by default, and it changes nothing outside that one block of constants
# (src/core1/interaction_sim.c) - the load build and the baseline build differ by exactly that.
option(POD_LOAD_TEST "Build with sustained-load interaction pacing (duplex test Phase 5)" OFF)
if (POD_LOAD_TEST)
    target_compile_definitions(auris_pod PRIVATE POD_LOAD_TEST=1)
    message(STATUS "Auris Pod: LOAD TEST pacing enabled - not a baseline build")
endif ()

target_link_libraries(auris_pod PRIVATE
    pico_stdlib
    pico_multicore
    pico_unique_id
    tinyusb_device
    hardware_pio
    hardware_dma
)

pico_add_extra_outputs(auris_pod)

