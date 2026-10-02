# Spike: can the Pod reboot itself into the boot ROM's USB loader, and can the PC then write an image?
# Throwaway brick (src/Auris.Pod/CLAUDE.md §7); see README.md. Same toolchain as the Pod.
cmake_minimum_required(VERSION 3.13)

if (NOT DEFINED ENV{PICO_SDK_PATH} AND NOT DEFINED PICO_SDK_PATH)
    set(PICO_SDK_PATH "<ProgramFiles>/RaspberryPi/pico-sdk")
endif ()
# The brick touches neither flash nor the panel, so the stock board is enough.
set(PICO_BOARD pico2 CACHE STRING "Board type")

include(${CMAKE_CURRENT_LIST_DIR}/../../../src/Auris.Pod/pico_sdk_import.cmake)

project(fw_update_bootsel C CXX ASM)
pico_sdk_init()

add_executable(fw_update_bootsel main.c)
target_link_libraries(fw_update_bootsel pico_stdlib pico_bootrom)
pico_add_extra_outputs(fw_update_bootsel)
