# Post-build guard for the flash map in src/storage/flash_layout.h.
#
# The linker knows nothing about the reserved regions - it is told the size of flash and nothing
# about what we intend to do with the far end of it. "Reserved" is therefore only a word until
# something checks, and reserved-by-convention is precisely how such regions get quietly stomped:
# an image that grew past the blob region's start would overwrite it with no diagnostic at all.
#
# This converts that silent corruption into a failed build.
if (NOT EXISTS "${IMAGE}")
    message(FATAL_ERROR "image bound check: '${IMAGE}' not found - did pico_add_extra_outputs run?")
endif ()

file(SIZE "${IMAGE}" IMAGE_BYTES)

if (IMAGE_BYTES GREATER LIMIT)
    message(FATAL_ERROR
        "Firmware image is ${IMAGE_BYTES} bytes, over the ${LIMIT}-byte budget set by "
        "POD_FLASH_IMAGE_LIMIT in src/storage/flash_layout.h.\n"
        "The image would run into the reserved blob region at that offset. Either shrink it, or "
        "move the region boundary - but moving it is a migration for every Pod that has already "
        "stored settings, not an edit.")
endif ()

math(EXPR IMAGE_PCT "${IMAGE_BYTES} * 100 / ${LIMIT}")
message(STATUS "Auris Pod image: ${IMAGE_BYTES} bytes (${IMAGE_PCT}% of the ${LIMIT}-byte budget)")
