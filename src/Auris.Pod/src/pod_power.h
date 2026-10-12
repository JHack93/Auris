// Low-power suspend: what the Pod does with its clock while the host sleeps
// (docs/pod/02-usb-transport.md §2.10).
//
// A suspended bus allows a bus-powered device ~2.5 mA. The panel and touch are Core 1's to switch
// off (core1/core1_main.c); the clock and the core voltage are Core 0's, and come down only once
// Core 1 reports the Pod dark, because the panel and touch shut-down sequences run on the bus clocks
// derived from clk_sys. They go back up before the resume is published to Core 1, so nothing on
// Core 1 ever runs a wake-up sequence at the low clock.
#pragma once

#include <stdbool.h>

#include "pod_state.h"

// Core 1: the panel and touch are off (true), or about to be switched back on (false).
void pod_power_set_core1_dark(bool dark);

// Core 0, from its loop: lowers the clock and voltage once the bus is suspended and Core 1 is dark.
void pod_power_service(const pod_state_t *state);

// Core 0: back to the full clock and voltage, if they were lowered. Called before anything that ends
// a suspend is published.
void pod_power_full_speed(void);
