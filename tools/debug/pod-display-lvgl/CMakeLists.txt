set(PICO_BOARD pico2 CACHE STRING "Board type")

cmake_minimum_required(VERSION 3.12)

set(PICO_SDK_PATH "<ProgramFiles>/RaspberryPi/pico-sdk" CACHE PATH "Path to the Raspberry Pi Pico SDK")

# Pull in SDK (must be before project)
include(pico_sdk_import.cmake)

project(pod_display_lvgl C CXX ASM)

set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 17)

if (PICO_SDK_VERSION_STRING VERSION_LESS "2.1.0")
    message(FATAL_ERROR "Raspberry Pi Pico SDK version 2.1.0 (or later) required. Your version is ${PICO_SDK_VERSION_STRING}")
endif()

# Initialize the SDK
pico_sdk_init()

add_compile_options(
        -Wall
        -Wno-format          # int != int32_t as far as the compiler is concerned because gcc has int32_t as long int
        -Wno-unused-function # we have some for the docs that aren't called
        )
if (CMAKE_C_COMPILER_ID STREQUAL "GNU")
    add_compile_options(-Wno-maybe-uninitialized)
endif()

# Vendored WaveShare BSP (verbatim copy from auris-demo-materials, WaveShare
# Resources/RP2350-Touch-AMOLED-1.43-Demo-V2.0/C/libraries/bsp) - own copy for
# this brick, per tools/debug/pod-display-bringup/README.md's note that bsp/
# is not shared between bricks.
add_subdirectory(bsp)

# Vendored LVGL (trimmed copy from the same repo's libraries/lvgl - see
# README.md "What was left out of the vendor copy" for exactly what was
# dropped and why). Defines the `lvgl` and `lvgl::demos` targets via the
# library's own untouched env_support/cmake/custom.cmake.
add_subdirectory(lvgl)

if (TARGET tinyusb_device)
    add_executable(pod_display_lvgl
            lvgl_example.c
            lv_port/lv_port_disp.c
            lv_port/lv_port_indev.c
            )

    target_link_libraries(pod_display_lvgl
        pico_stdlib
        lvgl
        lvgl::demos
        bsp
    )

    # enable usb output, disable uart output - matches the vendor example;
    # per docs/clipboard/pod-firmware-brainstorm.md this is only viable for
    # throwaway tools/debug/ bricks like this one, not real Pod firmware.
    pico_enable_stdio_usb(pod_display_lvgl 1)
    pico_enable_stdio_uart(pod_display_lvgl 0)

    pico_add_extra_outputs(pod_display_lvgl)
elseif(PICO_ON_DEVICE)
    message("Skipping pod_display_lvgl because TinyUSB submodule is not initialized in the SDK")
endif()
