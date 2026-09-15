set(PICO_BOARD pico2 CACHE STRING "Board type")

cmake_minimum_required(VERSION 3.12)

set(PICO_SDK_PATH "<ProgramFiles>/RaspberryPi/pico-sdk" CACHE PATH "Path to the Raspberry Pi Pico SDK")

# Pull in SDK (must be before project)
include(pico_sdk_import.cmake)

project(pod_display_bringup C CXX ASM)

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
# Resources/RP2350-Touch-AMOLED-1.43-Demo-V2.0/C/libraries/bsp) - builds the
# whole directory as one "bsp" static library, same as the vendor's own
# CMakeLists.txt, so this brick links against it identically to how the
# vendor demo does.
add_subdirectory(bsp)

if (TARGET tinyusb_device)
    add_executable(amoled_flush_rgb
            amoled_flush_rgb.c
            )

    target_link_libraries(amoled_flush_rgb
        pico_stdlib
        bsp
    )

    # enable usb output, disable uart output - matches the vendor example;
    # per docs/clipboard/pod-firmware-brainstorm.md this is only viable for
    # throwaway tools/debug/ bricks like this one, not real Pod firmware.
    pico_enable_stdio_usb(amoled_flush_rgb 1)
    pico_enable_stdio_uart(amoled_flush_rgb 0)

    pico_add_extra_outputs(amoled_flush_rgb)
elseif(PICO_ON_DEVICE)
    message("Skipping amoled_flush_rgb because TinyUSB submodule is not initialized in the SDK")
endif()
