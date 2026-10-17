# Auris Pod firmware. Toolchain confirmed working end-to-end (docs/pod/07-toolchain-build.md §7):
# pico-sdk 2.3.1 (found through PICO_SDK_PATH), picotool 2.3.1, ARM GNU Toolchain 15.2.1 (xPack).
# Board: WaveShare RP2350 Touch AMOLED 1.43". Declared as pico2 until 2026-09-20, copying the
# vendor's own top-level CMakeLists.txt - which is wrong about the flash size, harmlessly for
# their demos and not harmlessly for ours. See boards/waveshare_rp2350_touch_amoled_143.h.

set(PICO_BOARD_HEADER_DIRS ${CMAKE_CURRENT_LIST_DIR}/boards)
set(PICO_BOARD waveshare_rp2350_touch_amoled_143 CACHE STRING "Board type")

cmake_minimum_required(VERSION 3.13)

# Three builds, mirroring the PC side's (docs/service/18-release-variants.md §18.3):
#
#   Debug        unoptimised (-O0), developer tools ON    - a developer's local build, the default here
#   Dev-Release  optimised,         developer tools ON    - tools/release/build-pod-release.ps1 -Dev
#   Release      optimised,         developer tools OFF   - tools/release/build-pod-release.ps1
#
# pico-sdk defaults an unspecified build type to Release, which silently made every local build an
# optimised one; the default is set to Debug here, before the SDK gets the chance. Release is always
# asked for explicitly, by the release script.
if (NOT CMAKE_BUILD_TYPE)
    set(CMAKE_BUILD_TYPE Debug CACHE STRING "Debug, or Release (the release script's choice)" FORCE)
endif ()
# pico-sdk's Debug is -Og. Debug here means unoptimised.
# A normal variable rather than a cache entry, so it wins over whatever an older build folder cached
# (the SDK's option() honours it, CMP0077).
set(PICO_DEOPTIMIZED_DEBUG ON)

include(pico_sdk_import.cmake)

project(auris_pod C CXX ASM)

set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 17)

if (PICO_SDK_VERSION_STRING VERSION_LESS "2.1.0")
    message(FATAL_ERROR "Raspberry Pi Pico SDK version 2.1.0 (or later) required. Your version is ${PICO_SDK_VERSION_STRING}")
endif ()

pico_sdk_init()

if (NOT TARGET tinyusb_device)
    message(FATAL_ERROR "TinyUSB device support not available for this pico-sdk build — Auris Pod needs it (root CLAUDE.md §2, docs/root/05-interoperability.md §5.3).")
endif ()

# Developer tools: the render benchmark and the chip-temperature readout today, the dev-tools panel
# later (docs/pod/04-display-rendering.md §4.9). On by default in Debug only; a Dev-Release is a Release with this turned
# on (see the table at the top). The release script passes it explicitly either way, so a stale
# cache can never decide it. Decided here, before any target, because the clock below follows it.
if (CMAKE_BUILD_TYPE STREQUAL "Debug")
    set(POD_DEV_TOOLS_DEFAULT ON)
else ()
    set(POD_DEV_TOOLS_DEFAULT OFF)
endif ()
option(POD_DEV_TOOLS "Include developer tools (render benchmark, temperature)" ${POD_DEV_TOOLS_DEFAULT})

# System clock in MHz: 220 in every build (user, 2026-09-28 for dev builds, confirmed stable for the
# normal release 2026-10-08); 150, the RP2350's rated speed, and 200 stay selectable for comparison.
# The settings each value implies live in the board header, which refuses any other value. Project-wide rather than per target, because the SDK's clock setup is compiled into more
# than one target here (the lvgl library links pico_stdlib too), and every copy must agree.
set(POD_SYS_CLK_MHZ 220 CACHE STRING "System clock in MHz: 220, or 150 / 200 for comparison")
add_compile_definitions(POD_SYS_CLK_MHZ=${POD_SYS_CLK_MHZ})
message(STATUS "Auris Pod system clock: ${POD_SYS_CLK_MHZ} MHz")

add_executable(auris_pod
    src/main.c
    src/usb_descriptors.c
    src/auris_link.c
    src/control_link.c
    src/pod_state.c
    src/watchdog.c
    src/pod_power.c
    src/tunables.c
    src/tunable_set.c
    src/bulk_transfer.c
    src/pod_settings.c
    src/pod_image.c
    src/storage/flash_raw.c
    src/storage/settings_store.c
    src/storage/xip_map.c
    src/ipc/event_ring.c
    src/ipc/rings.c
    src/ipc/state_mailbox.c
    src/core1/core1_main.c
    src/display/qspi_pio.c
    src/display/co5300.c
    src/display/panel_delivery.c
    src/touch/ft6146.c
    src/ui/input_tunables.c
    src/ui/lv_port.c
    src/ui/main_screen.c
    src/ui/settings_panel.c
    src/ui/updating_screen.c
    src/ui/i18n.c
    src/ui/text_wrap.c
    src/ui/auris_icons_128.c
    src/ui/auris_icons_48.c
    src/ui/auris_icons_32.c
    src/ui/auris_text_24.c
    src/ui/auris_text_18.c
)

# LVGL 8.4.0, vendored at lib/lvgl (docs/pod/04-display-rendering.md §4.4 for the v8-over-v9 decision, lib/lvgl/README.auris.md
# for provenance and what was trimmed). Upstream's own CMakeLists is not used: it builds targets for
# the examples and demos folders this copy deliberately does not carry, so it would fail on an empty
# glob. This is the same file list it would produce, minus those.
file(GLOB_RECURSE LVGL_SOURCES CONFIGURE_DEPENDS ${CMAKE_CURRENT_LIST_DIR}/lib/lvgl/src/*.c)
add_library(lvgl STATIC ${LVGL_SOURCES})
target_compile_definitions(lvgl PUBLIC LV_CONF_INCLUDE_SIMPLE LV_LVGL_H_INCLUDE_SIMPLE)
# lib/lvgl so <lvgl.h> resolves, src/ so LVGL finds OUR lv_conf.h rather than the vendored template.
target_include_directories(lvgl SYSTEM PUBLIC
    ${CMAKE_CURRENT_LIST_DIR}/lib/lvgl
    ${CMAKE_CURRENT_LIST_DIR}
)
target_link_libraries(lvgl PUBLIC pico_stdlib)

# LVGL's on-screen frame-rate and heap monitors, for measuring on hardware (lv_conf.h). A
# diagnostic build only: the labels sit over the UI.
option(POD_PERF_MONITOR "Show LVGL's performance and memory monitors" OFF)
if (POD_PERF_MONITOR)
    target_compile_definitions(lvgl PUBLIC POD_PERF_MONITOR)
endif ()

# The developer tools' sources (POD_DEV_TOOLS is decided above, before the targets).
if (POD_DEV_TOOLS)
    target_sources(auris_pod PRIVATE src/ui/dev_tools.c src/ui/render_bench.c src/temp_monitor.c src/chip_info.c src/usb_bus_probe.c
        src/ipc/diag_mailbox.c)
    # The chip's temperature sensor, sampled on Core 0 (temp_monitor.c). Nothing else uses the ADC.
    target_link_libraries(auris_pod PRIVATE hardware_adc)
    # The draw profile's view into LVGL functions that are not draw callbacks (lv_port.c, __wrap_*):
    # the linker redirects every call to them from another file, so LVGL itself stays unmodified.
    target_link_options(auris_pod PRIVATE
        "LINKER:--wrap=lv_draw_label,--wrap=lv_obj_init_draw_rect_dsc,--wrap=lv_obj_get_style_prop,--wrap=lv_obj_update_layout")
    # The build's name, printed on the benchmark summary so every result says what produced it.
    if (CMAKE_BUILD_TYPE STREQUAL "Debug")
        set(POD_BUILD_NAME "Debug")
    else ()
        set(POD_BUILD_NAME "Dev-Release")
    endif ()
    target_compile_definitions(auris_pod PRIVATE POD_DEV_TOOLS POD_BUILD_TYPE="${POD_BUILD_NAME}")
endif ()

# The build as the PC sees it: carried in Handshake and declared as binary info (src/usb_descriptors.h,
# docs/pod/07-toolchain-build.md §7.2). Follows the developer tools, not the optimisation: a build without them is
# Release to the PC whatever its flags, since what the PC gates on is the tools being there.
if (NOT POD_DEV_TOOLS)
    set(POD_BUILD_TYPE_ID 0) # AURIS_POD_BUILD_TYPE_RELEASE
elseif (CMAKE_BUILD_TYPE STREQUAL "Debug")
    set(POD_BUILD_TYPE_ID 2) # AURIS_POD_BUILD_TYPE_DEBUG
else ()
    set(POD_BUILD_TYPE_ID 1) # AURIS_POD_BUILD_TYPE_DEV_RELEASE
endif ()
target_compile_definitions(auris_pod PRIVATE POD_BUILD_TYPE_ID=${POD_BUILD_TYPE_ID})

# The panel's QSPI bus is a PIO program, not a hardware peripheral (docs/pod/04-display-rendering.md §4.1). The
# assembled header lands in the build tree, which is why that is on the include path below.
pico_generate_pio_header(auris_pod ${CMAKE_CURRENT_LIST_DIR}/src/display/qspi_pio.pio)

target_include_directories(auris_pod PRIVATE
    src
    generated
    ${CMAKE_CURRENT_BINARY_DIR}
)

# No stdio over USB (pico_enable_stdio_usb) — the real descriptor set is vendor-class
# only (docs/pod/02-usb-transport.md §2), no CDC interface exists to carry it (docs/pod/06-execution-budget.md §6.6). No UART wired
# up yet either (docs/pod/07-toolchain-build.md §7). On-device observability is the dev-tools PAGE
# (docs/pod/04-display-rendering.md §4.9), which is deliberately not a USB channel: a channel over USB goes dark in the one case
# that most needs watching, the host being gone. The WinUSB test bench
# (tests/Auris.PodTestBench) remains the host-side half.
pico_enable_stdio_usb(auris_pod 0)
pico_enable_stdio_uart(auris_pod 0)

target_link_libraries(auris_pod PRIVATE
    pico_stdlib
    pico_multicore
    pico_unique_id
    # rom_reset_usb_boot, for entering the loader on EnterLoader (docs/pod/10-firmware-update.md §10.2).
    pico_bootrom
    tinyusb_device
    hardware_pio
    hardware_dma
    hardware_i2c
    hardware_flash
    hardware_xip_cache
    # Brings flash_safe_execute, which owns the cross-core lockout a flash write needs. Doing that
    # by hand was the piece of this most likely to be got subtly wrong (src/storage/flash_raw.c).
    pico_flash
    lvgl
)

# The rendering hot path runs from SRAM rather than flash (linker/default_text_excludes.incl): one
# overridden piece of the SDK's modular linker script, not a copy of the whole script.
pico_add_linker_script_override_path(auris_pod ${CMAKE_CURRENT_LIST_DIR}/linker GLOB_FILES)

# Core 1's stack: all of LVGL, the UI and touch run on it (docs/pod/03-multicore.md §3.4). The SDK default is 2 KB,
# which the Info page's refresh overran on 2026-10-01: the SDK sets MSPLIM at the stack's bottom, so
# an overrun is a fault, and a faulted core reads as a watchdog reset. 4 KB is the whole SCRATCH_X
# bank the stack already lives in, so it costs no RAM. The Info page shows the measured peak in dev
# builds (chip_info.h); a stack that needs more moves to main RAM, sized from that figure.
target_compile_definitions(auris_pod PRIVATE PICO_CORE1_STACK_SIZE=0x1000)

# A try-before-you-buy image (docs/pod/10-firmware-update.md §10.5): after an update the boot ROM gives it one trial
# boot, and it keeps itself only by confirming (src/pod_image.h), so an image that never
# works falls back to the previous slot on its own.
target_compile_definitions(auris_pod PRIVATE PICO_CRT0_IMAGE_TYPE_TBYB=1)

# The firmware version as standard binary info, read from src/pod_version.h - still its only
# source. Auris Service reads it from a staged UF2 to check it is the version it was asked to
# install (docs/service/23-pod-firmware-update.md §23.5); picotool shows it too.
# Read at configure time, so a version bump must re-run configure: without this an existing build folder kept stamping
# the old version, and Service refused its image as the wrong one (2026-10-17).
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS ${CMAKE_CURRENT_LIST_DIR}/src/pod_version.h)
file(STRINGS ${CMAKE_CURRENT_LIST_DIR}/src/pod_version.h POD_VERSION_LINES REGEX "#define AURIS_POD_FIRMWARE_(MAJOR|MINOR|PATCH) ")
foreach (part MAJOR MINOR PATCH)
    string(REGEX MATCH "AURIS_POD_FIRMWARE_${part} ([0-9]+)" _ "${POD_VERSION_LINES}")
    # Copied before checking: an if(... MATCHES ...) resets CMAKE_MATCH_<n> itself.
    set(POD_VERSION_${part} "${CMAKE_MATCH_1}")
    if (NOT POD_VERSION_${part} MATCHES "^[0-9]+$")
        message(FATAL_ERROR "AURIS_POD_FIRMWARE_${part} not found in src/pod_version.h")
    endif ()
endforeach ()
pico_set_program_version(auris_pod "${POD_VERSION_MAJOR}.${POD_VERSION_MINOR}.${POD_VERSION_PATCH}")

pico_add_extra_outputs(auris_pod)

# The A/B partition table (docs/pod/10-firmware-update.md §10.4, src/storage/flash_layout.h), built from pt.json beside
# this file: pt.bin is the 8 KB Service writes at 0x0 when it moves a Pod onto the slots, pt.uf2
# the same for a manual install. Built with the image so the two always come from one commit.
add_custom_command(TARGET auris_pod POST_BUILD
    COMMAND picotool partition create --quiet ${CMAKE_CURRENT_LIST_DIR}/pt.json $<TARGET_FILE_DIR:auris_pod>/pt.bin
    COMMAND picotool partition create --quiet ${CMAKE_CURRENT_LIST_DIR}/pt.json $<TARGET_FILE_DIR:auris_pod>/pt.uf2
    VERBATIM)

# Keeps src/storage/flash_layout.h honest - see cmake/check_image_bounds.cmake for why the
# linker cannot do this for us. LIMIT must match POD_FLASH_SLOT_BYTES in that header: an image has
# to fit one slot.
add_custom_command(TARGET auris_pod POST_BUILD
    COMMAND ${CMAKE_COMMAND}
        -DIMAGE=$<TARGET_FILE_DIR:auris_pod>/auris_pod.bin
        -DLIMIT=2088960
        -P ${CMAKE_CURRENT_LIST_DIR}/cmake/check_image_bounds.cmake
    VERBATIM)

