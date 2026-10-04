// The on-Pod debug screen (docs/pod/04-display-rendering.md §4.9; why it exists:
// docs/pod/02-usb-transport.md §2.9).
//
// It exists because five distinct firmware states all present identically from the host — the Pod
// simply stops emitting: ServiceStopping, HandshakeRejected, orphaned, audio-unavailable, and
// service-died-silently. Phases 5 and 6 of the duplex campaign cannot tell them apart without it,
// which is why this is a prerequisite rather than a convenience.
//
// It is deliberately a SCREEN and not a USB debug channel: a channel over USB goes dark in the one
// case that most needs watching, the host being gone, and the Bulk pair would also break docs/pod/02-usb-transport.md §2.3's
// channel exclusivity and introduce the contention it was meant to measure.
//
// Core 1 only.
#pragma once

// Brings up the panel and paints the first frame. `beat` is pulsed through the panel's blocking
// bring-up delays — see the docs/pod/03-multicore.md §3.4 note in display/co5300.h.
void debug_screen_init(void (*beat)(void));

// Reads both mailboxes and repaints whatever changed. Cheap enough to call from anywhere the
// render core passes through, including inside a simulated gesture — which matters, because a
// bracket is exactly when the interesting things happen.
void debug_screen_tick(void);
