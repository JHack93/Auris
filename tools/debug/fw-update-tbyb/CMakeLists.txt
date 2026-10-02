# Spike: A/B slots with try-before-you-buy - does the boot ROM fall back to the old slot when a new image is not
# bought, including one that hangs? Throwaway brick (src/Auris.Pod/CLAUDE.md §7); see README.md.
cmake_minimum_required(VERSION 3.13)

if (NOT DEFINED ENV{PICO_SDK_PATH} AND NOT DEFINED PICO_SDK_PATH)
    set(PICO_SDK_PATH "<ProgramFiles>/RaspberryPi/pico-sdk")
endif ()
# No panel and no touch: the brick reports over USB serial, so the stock board is enough. Flash is only read with
# raw commands at physical offsets, which do not depend on the board's declared flash size.
set(PICO_BOARD pico2 CACHE STRING "Board type")

include(${CMAKE_CURRENT_LIST_DIR}/../../../src/Auris.Pod/pico_sdk_import.cmake)

project(fw_update_tbyb C CXX ASM)
pico_sdk_init()

# One source, four images. TAG is what each prints, so the console shows which one is running.
#   tbyb_old       - a normal (non-TBYB) image: the "firmware already on the Pod"
#   tbyb_new       - TBYB: runs, and keeps itself only when told to ('b')
#   tbyb_hang      - TBYB: hangs before USB comes up, never able to accept a command
#   tbyb_wd_hang   - TBYB: starts its own watchdog first (as Auris does), then hangs
function(add_brick name tag tbyb behaviour)
    add_executable(${name} main.c)
    target_compile_definitions(${name} PRIVATE
        BRICK_TAG="${tag}"
        BRICK_BEHAVIOUR=${behaviour}
        PICO_CRT0_IMAGE_TYPE_TBYB=${tbyb})
    target_link_libraries(${name} pico_stdlib pico_bootrom hardware_flash hardware_watchdog hardware_xip_cache)
    pico_enable_stdio_usb(${name} 1)
    pico_enable_stdio_uart(${name} 0)
    if (ARGN STREQUAL "HASHED")
        pico_hash_binary(${name})
    endif ()
    pico_add_extra_outputs(${name})
endfunction()

add_brick(tbyb_old     "OLD"        0 0)
add_brick(tbyb_new     "NEW"        1 0)
add_brick(tbyb_hang    "HANG"       1 1)
add_brick(tbyb_wd_hang "WD-HANG"    1 2)

# Spike 3: OLD with a SHA-256 hash of the image in its metadata, which the boot ROM checks before booting it -
# does that make a half-written image unbootable (back to the loader) rather than started and stuck?
add_brick(tbyb_old_hashed "OLD-HASHED" 0 0 HASHED)
